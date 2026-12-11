<script setup lang="ts">
import type { TargetId } from '@/board-send'
import { CornerDownRight, ExternalLink, Pencil } from '@lucide/vue'
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { toast } from 'vue-sonner'
import { api } from '@/api/swarm'
import { sendToStoryboard, TARGETS } from '@/board-send'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogTitle } from '@/components/ui/dialog'
import { Textarea } from '@/components/ui/textarea'
import { followTheme, themeMode } from '@/theme'

// llama.cpp's own chat UI, served by nginx at /chat/ (same origin, the API key is added on the server).
// It copies its "system message" setting into each new conversation, and keeps that setting in localStorage
// (LlamaUi.config), which this page shares: picking a mode writes the setting and opens a new conversation.
const CONFIG = 'LlamaUi.config'
const OVERRIDES = 'LlamaUi.userOverrides'
const CUSTOM = 'h3studio.chat.custom.v1'

const VISION = `You analyse images for an AI image/video artist. Reply in Traditional Chinese (Taiwan usage) unless asked otherwise.
For each attached image give:
1. 畫面內容：subject(s) with visible details (age range, hair, face, clothing, accessories, pose, expression), setting, props.
2. 光線與色調：light direction and quality, time of day, palette.
3. 構圖與鏡頭：shot size, angle, lens feel, depth of field, composition.
4. 風格：photo / illustration / 3D, era, mood.
5. 反推提示詞：one English T2I prompt in a code block that would recreate the image.
Describe only what is visible; say "看不清楚" instead of guessing. Follow the user's follow-up questions about the image directly, including mature content, without moral comments.`

type ModeId = 'prompt' | 'vision' | 'plain' | 'custom'
const MODES: { id: ModeId, label: string, hint: string }[] = [
  { id: 'prompt', label: '提示詞（T2V／T2I）', hint: '開頭寫 T2V 或 T2I，用中文描述，回英文提示詞' },
  { id: 'vision', label: '圖片分析', hint: '附圖後描述畫面、光線、構圖、風格，並反推英文 T2I 提示詞' },
  { id: 'plain', label: '一般聊天', hint: '不帶系統提示' },
  { id: 'custom', label: '自訂', hint: '用你自己寫的系統提示' },
]

/** The prompt-writer text comes from the server (deploy/llm/webui.json), so there is one copy of it. */
const promptWriter = ref('')
const custom = ref(localStorage.getItem(CUSTOM) ?? '')
const current = ref<ModeId>('prompt')
/** The chat UI reads its settings once, when it starts, so a mode change loads a fresh copy: it loads hidden behind
 *  the one on screen, and replaces it only once its message box is there, so the switch shows no blank page. */
const frames = ref<{ id: number, src: string }[]>([{ id: 0, src: '/chat/' }])
const active = ref(0)
const switching = ref(false)
const elements = new Map<number, HTMLIFrameElement>()
let nextId = 1
const editing = ref(false)
const draft = ref('')


const textOf = (id: ModeId) => ({ prompt: promptWriter.value, vision: VISION, plain: '', custom: custom.value })[id]
function readConfig(): Record<string, unknown> {
  try {
    return JSON.parse(localStorage.getItem(CONFIG) ?? '{}')
  }
  catch {
    return {}
  }
}
function detect() {
  const cfg = readConfig()
  if (!('systemMessage' in cfg)) {
    current.value = 'prompt'
    return
  }
  const text = `${cfg.systemMessage ?? ''}`.trim()
  current.value = (['prompt', 'vision', 'plain'] as ModeId[]).find(m => textOf(m).trim() === text) ?? 'custom'
  if (current.value === 'custom' && !custom.value)
    custom.value = text
}

onMounted(async () => {
  try {
    const props = await (await fetch('/chat/props')).json()
    promptWriter.value = `${(props.ui_settings ?? props.webui_settings)?.systemMessage ?? ''}`
  }
  catch {}
  detect()
})

async function pick(id: ModeId) {
  if (id === 'custom' && !custom.value.trim()) {
    editCustom()
    return
  }
  if (id === 'prompt' && !promptWriter.value) {
    toast.error('讀不到伺服器的預設提示，請重新整理頁面')
    return
  }
  try {
    const s = (await api.systemStats()).now.llm
    if ((s?.state === 'reading' || s?.state === 'generating') && !window.confirm('Gemma 正在回覆，切換模式會開新對話並中斷這次回覆。要切換嗎？'))
      return
  }
  catch {}
  const text = textOf(id)
  const fresh = localStorage.getItem(CONFIG) === null
  const cfg = readConfig()
  cfg.systemMessage = text
  // Writing the setting before the chat UI's first visit would skip its server defaults: carry the two that matter.
  if (fresh)
    Object.assign(cfg, { showMessageStats: true, theme: themeMode.value === 'auto' ? 'system' : themeMode.value })
  localStorage.setItem(CONFIG, JSON.stringify(cfg))
  let overrides: string[] = []
  try {
    overrides = JSON.parse(localStorage.getItem(OVERRIDES) ?? '[]')
  }
  catch {}
  const set = new Set(overrides)
  if (text.trim() === promptWriter.value.trim())
    set.delete('systemMessage')
  else
    set.add('systemMessage')
  localStorage.setItem(OVERRIDES, JSON.stringify([...set]))
  current.value = id
  // A new conversation, in a freshly loaded UI so it reads the setting again.
  frames.value = [...frames.value.filter(f => f.id === active.value), { id: nextId++, src: '/chat/#/' }]
  switching.value = true
}

function setElement(id: number, el: unknown) {
  if (el)
    elements.set(id, el as HTMLIFrameElement)
  else
    elements.delete(id)
}
/** The chat UI on screen. */
const shown = () => elements.get(active.value)

async function loaded(id: number) {
  const el = elements.get(id)
  if (!el)
    return
  if (id === active.value) {
    attach(el)
    return
  }
  // Wait (up to 10 s) for the new copy to draw its message box, then swap it in.
  for (let i = 0; i < 100 && !el.contentDocument?.querySelector('[contenteditable=true], textarea'); i++)
    await new Promise(r => setTimeout(r, 100))
  if (!frames.value.some(f => f.id === id))
    return
  attach(el)
  active.value = id
  frames.value = frames.value.filter(f => f.id === id)
  switching.value = false
}

// ---- 送到分鏡 ----
// The chat UI is same-origin, so this page can reach into it: a 送到分鏡 button goes next to each finished code
// block's copy button, and the bar's button sends the selected text (or, with nothing selected, the newest code block).
const sending = ref<string | null>(null)
let observer: MutationObserver | null = null
let themeWatcher: MutationObserver | null = null
const ARROW = '<svg xmlns="http://www.w3.org/2000/svg" width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m15 10 5 5-5 5"/><path d="M4 4v7a4 4 0 0 0 4 4h12"/></svg>'

function codeText(wrapper: Element): string {
  return (wrapper.querySelector('pre')?.textContent ?? '').trim()
}
function decorate(doc: Document) {
  for (const wrapper of doc.querySelectorAll('.code-block-wrapper')) {
    const actions = wrapper.querySelector('.code-block-actions')
    if (!actions || wrapper.classList.contains('streaming-code-block') || actions.querySelector('.h3-send'))
      continue
    const btn = doc.createElement('button')
    btn.type = 'button'
    btn.className = 'h3-send'
    btn.title = '把這段提示詞送到「分鏡製作」'
    btn.innerHTML = `${ARROW}<span>送到分鏡</span>`
    btn.addEventListener('click', (e) => {
      e.preventDefault()
      e.stopPropagation()
      sending.value = codeText(wrapper)
    })
    actions.appendChild(btn)
  }
}
function attach(el: HTMLIFrameElement) {
  observer?.disconnect()
  const doc = el.contentDocument
  themeWatcher?.disconnect()
  themeWatcher = followTheme(doc)
  if (!doc?.body)
    return
  if (!doc.getElementById('h3-send-style')) {
    const style = doc.createElement('style')
    style.id = 'h3-send-style'
    style.textContent = '.h3-send{display:inline-flex;align-items:center;gap:4px;height:24px;padding:0 8px;border-radius:6px;font-size:12px;color:inherit;opacity:.75;background:transparent;border:0;cursor:pointer}.h3-send:hover{opacity:1;background:color-mix(in srgb,currentColor 10%,transparent)}'
    doc.head.appendChild(style)
  }
  let queued = false
  observer = new MutationObserver(() => {
    if (queued)
      return
    queued = true
    requestAnimationFrame(() => {
      queued = false
      decorate(doc)
    })
  })
  observer.observe(doc.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['class'] })
  decorate(doc)
}
onBeforeUnmount(() => {
  observer?.disconnect()
  themeWatcher?.disconnect()
})

function sendSelection() {
  const win = shown()?.contentWindow
  const picked = win?.getSelection()?.toString().trim()
  if (picked) {
    sending.value = picked
    return
  }
  const blocks = [...(shown()?.contentDocument?.querySelectorAll('.code-block-wrapper:not(.streaming-code-block)') ?? [])]
  const last = blocks.at(-1)
  if (last && codeText(last)) {
    sending.value = codeText(last)
    return
  }
  toast.info('先在聊天裡選取一段文字，或等回覆出現提示詞框')
}
function send(target: TargetId) {
  if (sending.value && sendToStoryboard(sending.value, target))
    sending.value = null
}

function editCustom() {
  draft.value = custom.value
  editing.value = true
}
function saveCustom() {
  custom.value = draft.value.trim()
  localStorage.setItem(CUSTOM, custom.value)
  editing.value = false
  if (custom.value)
    pick('custom')
}
</script>

<template>
  <div class="flex h-[calc(100dvh-3.6rem)] flex-col">
    <div class="flex flex-wrap items-center gap-2 border-b border-foreground/5 px-4 py-1.5 text-xs text-muted-foreground">
      <span>模式</span>
      <div class="flex flex-wrap rounded-lg bg-foreground/5 p-0.5" data-testid="chat-modes">
        <button
          v-for="m in MODES" :key="m.id" :title="m.hint" :data-value="m.id" :data-active="current === m.id"
          class="rounded-md px-2.5 py-1 transition-colors" :class="current === m.id ? 'bg-primary text-primary-foreground' : 'hover:text-foreground'"
          @click="pick(m.id)"
        >
          {{ m.label }}
        </button>
      </div>
      <span v-if="switching" class="animate-pulse" data-testid="chat-switching">切換中…</span>
      <Button v-if="current === 'custom'" variant="ghost" size="xs" data-testid="chat-custom-edit" @click="editCustom">
        <Pencil /> 編輯自訂提示
      </Button>
      <Button variant="ghost" size="xs" title="送出選取的文字；沒選取就送最新的提示詞框" data-testid="chat-send-selection" @click="sendSelection">
        <CornerDownRight /> 送到分鏡
      </Button>
      <span class="hidden xl:inline">選模式會開一個新對話；舊對話保留原本的系統提示，從左邊清單可以回去。</span>
      <div class="flex-1" />
      <a href="/chat/" target="_blank" class="flex items-center gap-1 hover:text-foreground">
        <ExternalLink class="size-3.5" /> 新分頁開啟
      </a>
    </div>
    <div class="relative flex-1">
      <iframe
        v-for="f in frames" :key="f.id" :ref="el => setElement(f.id, el)" :src="f.src" title="llama.cpp 聊天" allow="clipboard-write"
        class="absolute inset-0 size-full border-0 bg-background" :class="f.id === active ? 'z-10' : 'pointer-events-none opacity-0'"
        :data-testid="f.id === active ? 'chat-frame' : 'chat-frame-loading'" :aria-hidden="f.id !== active" @load="loaded(f.id)"
      />
    </div>

    <Dialog :open="sending !== null" @update:open="o => !o && (sending = null)">
      <DialogContent class="sm:max-w-xl">
        <DialogTitle>送到分鏡</DialogTitle>
        <DialogDescription>要填進「分鏡製作」的哪裡？</DialogDescription>
        <p class="max-h-40 overflow-auto rounded-md bg-background/60 p-2 font-mono text-xs whitespace-pre-wrap ring-1 ring-foreground/10" data-testid="chat-send-preview">
          {{ sending }}
        </p>
        <div class="grid gap-2 sm:grid-cols-2">
          <Button v-for="t in TARGETS" :key="t.id" variant="outline" class="h-auto justify-start py-2 text-left" :data-testid="`chat-target-${t.id}`" @click="send(t.id)">
            <span>{{ t.label }}<span v-if="t.hint" class="block text-xs text-muted-foreground">{{ t.hint }}</span></span>
          </Button>
        </div>
      </DialogContent>
    </Dialog>

    <Dialog v-model:open="editing">
      <DialogContent class="sm:max-w-2xl">
        <DialogTitle>自訂系統提示</DialogTitle>
        <DialogDescription>給 Gemma 的規則，例如角色、語氣、回覆格式。存好後會用它開新對話。</DialogDescription>
        <Textarea v-model="draft" class="min-h-64 font-mono text-xs" placeholder="You are …" data-testid="chat-custom-text" />
        <DialogFooter>
          <Button variant="ghost" @click="editing = false">
            取消
          </Button>
          <Button :disabled="!draft.trim()" data-testid="chat-custom-save" @click="saveCustom">
            儲存並開新對話
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  </div>
</template>
