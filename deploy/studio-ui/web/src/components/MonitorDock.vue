<script setup lang="ts">
import { Check, ChevronRight, Cpu, Pin, PinOff, ThermometerSun, TriangleAlert } from '@lucide/vue'
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import FillBar from '@/components/FillBar.vue'
import Sparkline from '@/components/Sparkline.vue'
import { fmt } from '@/lib/time'
import { KIND_LABEL, LLM_STATES, monitor, PART_LABEL, TEMP_BAD, TEMP_WARN, watchStats, PHASE_GPU_IDLE, phaseShort } from '@/monitor'
import { go } from '@/nav'

/** The floating load indicator: a small pill (what the GPU and Gemma are doing), and a panel with a little more. Drag it anywhere. */
const POS_KEY = 'h3studio.dock.v1'
const PIN_KEY = 'h3studio.dock.pinned'
const narrow = () => window.innerWidth < 640

const pinned = ref(localStorage.getItem(PIN_KEY) === '1')
const open = ref(pinned.value)
const poll = watchStats(open.value)
watch(open, v => poll.setDetailed(v))
watch(pinned, (v) => {
  localStorage.setItem(PIN_KEY, v ? '1' : '0')
  if (v)
    open.value = true
})

// ---- position: kept as distance from the right and bottom edges, so it stays put when the window is resized ----
function defaultPos() {
  return narrow() ? { right: 12, bottom: 96 } : { right: 16, bottom: 16 }
}
function loadPos(): { right: number, bottom: number } {
  try {
    const p = JSON.parse(localStorage.getItem(POS_KEY) ?? 'null')
    if (p && Number.isFinite(p.right) && Number.isFinite(p.bottom))
      return p
  }
  catch {}
  return defaultPos()
}
const pos = ref(loadPos())
const pill = ref<HTMLElement | null>(null)
const root = ref<HTMLElement | null>(null)
const size = ref({ w: window.innerWidth, h: window.innerHeight })
function clampPos() {
  const el = pill.value
  const w = el?.offsetWidth ?? 48
  const h = el?.offsetHeight ?? 40
  pos.value = {
    right: Math.min(Math.max(8, pos.value.right), Math.max(8, window.innerWidth - w - 8)),
    bottom: Math.min(Math.max(8, pos.value.bottom), Math.max(8, window.innerHeight - h - 8)),
  }
}
function onResize() {
  size.value = { w: window.innerWidth, h: window.innerHeight }
  clampPos()
}

let drag: { x: number, y: number, right: number, bottom: number, moved: boolean } | null = null
function down(e: PointerEvent) {
  if (e.button !== 0)
    return
  drag = { x: e.clientX, y: e.clientY, right: pos.value.right, bottom: pos.value.bottom, moved: false }
  ;(e.currentTarget as HTMLElement).setPointerCapture(e.pointerId)
}
function move(e: PointerEvent) {
  if (!drag)
    return
  const dx = e.clientX - drag.x
  const dy = e.clientY - drag.y
  if (!drag.moved && Math.hypot(dx, dy) < 5)
    return
  drag.moved = true
  pos.value = { right: drag.right - dx, bottom: drag.bottom - dy }
  clampPos()
}
function up() {
  if (!drag)
    return
  const moved = drag.moved
  drag = null
  if (moved)
    localStorage.setItem(POS_KEY, JSON.stringify(pos.value))
  else
    open.value = pinned.value ? true : !open.value
}
function key(e: KeyboardEvent) {
  if (e.key === 'Escape' && open.value && !pinned.value)
    open.value = false
}
function outside(e: PointerEvent) {
  if (open.value && !pinned.value && root.value && !root.value.contains(e.target as Node))
    open.value = false
}
/** Clicks inside the chat iframe never reach this document; the window losing focus to an iframe stands for them. */
function blurred() {
  if (open.value && !pinned.value && document.activeElement?.tagName === 'IFRAME')
    open.value = false
}
onMounted(() => {
  window.addEventListener('resize', onResize)
  window.addEventListener('blur', blurred)
  document.addEventListener('pointerdown', outside, true)
  document.addEventListener('keydown', key)
  requestAnimationFrame(clampPos)
})
onBeforeUnmount(() => {
  window.removeEventListener('resize', onResize)
  window.removeEventListener('blur', blurred)
  document.removeEventListener('pointerdown', outside, true)
  document.removeEventListener('keydown', key)
})

// ---- where the panel opens: towards the middle of the screen ----
const pillBox = computed(() => {
  const w = pill.value?.offsetWidth ?? 48
  const h = pill.value?.offsetHeight ?? 40
  const left = size.value.w - pos.value.right - w
  const top = size.value.h - pos.value.bottom - h
  return { centerX: left + w / 2, centerY: top + h / 2 }
})
const panelClass = computed(() => {
  if (size.value.w < 640)
    return 'fixed inset-x-2 bottom-2'
  const below = pillBox.value.centerY < size.value.h / 2
  const leftSide = pillBox.value.centerX < size.value.w / 2
  return ['absolute w-[22rem]', below ? 'top-full mt-2' : 'bottom-full mb-2', leftSide ? 'left-0' : 'right-0'].join(' ')
})

// ---- what to show ----
const s = computed(() => monitor.stats)
const gpu = computed(() => s.value?.now.gpu)
const llm = computed(() => s.value?.now.llm)
const running = computed(() => s.value?.queue.find(q => q.started) ?? null)
const waiting = computed(() => s.value?.queue.filter(q => !q.started).length ?? 0)
const jobPercent = computed(() => running.value ? Math.round(running.value.percent * 100) : 0)
/** A job holds the GPU but the GPU is not computing: SwarmUI/ComfyUI is loading a model (or preparing inputs). */
const gpuWaiting = computed(() => !!(running.value || phase.value) && (gpu.value?.load ?? 0) < 5)
/** What ComfyUI is doing now (also for generations started outside H3 Studio, e.g. straight in SwarmUI). */
const phase = computed(() => s.value?.comfy ?? null)
const phaseNote = computed(() => {
  const p = phase.value
  if (!p || !gpuWaiting.value)
    return ''
  if (PHASE_GPU_IDLE.has(p.phase))
    return p.phase === 'restart'
      ? '切換生圖／影片模型時會重開 ComfyUI，再重新讀取模型（約 1～4 分鐘），這段 GPU 不運算，使用率接近 0% 是正常的。'
      : '這一步主要在讀硬碟或搬資料，GPU 不運算，使用率接近 0% 是正常的。'
  return ''
})
const temp = computed(() => gpu.value?.temp_pkg)
const tempLevel = computed(() => temp.value === undefined ? 'ok' : temp.value >= TEMP_BAD ? 'bad' : temp.value >= TEMP_WARN ? 'warn' : 'ok')
const llmActive = computed(() => ['reading', 'generating', 'loading'].includes(llm.value?.state ?? ''))
const llmText = computed(() => {
  const l = llm.value
  if (!l)
    return ''
  if (l.state === 'generating')
    return `Gemma ${(l.tokens_per_second ?? 0).toFixed(1)} tok/s`
  if (l.state === 'reading')
    return `Gemma 讀取 ${l.prompt_tokens ? Math.round((l.prompt_processed ?? 0) / l.prompt_tokens * 100) : 0}%`
  if (l.state === 'loading')
    return 'Gemma 載入中'
  return ''
})
const offline = computed(() => !s.value || (monitor.error && Date.now() - monitor.updated > 10000))

// A short "done" mark when the running GPU job leaves the queue.
const finished = ref(false)
let finishedTimer: number | undefined
watch(() => running.value?.id, (now, before) => {
  if (before && !now) {
    finished.value = true
    clearTimeout(finishedTimer)
    finishedTimer = window.setTimeout(() => (finished.value = false), 4000)
  }
})

const pillLabel = computed(() => {
  if (offline.value)
    return '監控離線'
  const parts: string[] = []
  if (running.value)
    parts.push(`${KIND_LABEL[running.value.kind] ?? running.value.kind} ${jobPercent.value}%${phase.value ? ` · ${phaseShort(phase.value)}` : gpuWaiting.value ? ' · 載入模型' : ''}${waiting.value ? ` · 排隊 ${waiting.value}` : ''}`)
  else if (phase.value)
    parts.push(`ComfyUI ${phaseShort(phase.value)}`)
  if (llmText.value)
    parts.push(llmText.value)
  if (!parts.length)
    parts.push(finished.value ? '工作結束' : '閒置')
  return parts.join('  │  ')
})
const ariaLabel = computed(() => `系統狀態：${pillLabel.value}${temp.value !== undefined ? `，GPU ${temp.value}°C` : ''}。按一下${open.value ? '收起' : '展開'}，可拖動`)

const ring = computed(() => {
  const c = 2 * Math.PI * 8
  return { c, offset: c * (1 - (running.value ? running.value.percent : 0)) }
})
const elapsed = computed(() => {
  void monitor.updated
  return running.value?.started ? fmt(Math.max(0, (Date.now() - Date.parse(running.value.started)) / 1000)) : ''
})
const partText = computed(() => {
  const r = running.value
  if (!r || r.parts <= 1)
    return ''
  return `第 ${Math.min(r.part + 1, r.parts)}/${r.parts} ${PART_LABEL[r.kind] ?? '部分'}`
})
const hist = computed(() => s.value?.history ?? [])
const times = computed(() => hist.value.map(h => h.T))
const series = (k: 'Gpu' | 'VramGB' | 'Cpu' | 'TokensPerSecond') => hist.value.map(h => Number(h[k]) || 0)
const n = (v: number | undefined, d = 0) => v === undefined || v === null ? '—' : v.toFixed(d)
</script>

<template>
  <div ref="root" class="fixed z-40 select-none" :style="{ right: `${pos.right}px`, bottom: `${pos.bottom}px` }" data-testid="dock">
    <!-- the pill -->
    <button
      ref="pill" type="button" :aria-label="ariaLabel" :aria-expanded="open" data-testid="dock-pill"
      class="flex h-10 touch-none items-center gap-2 rounded-full border bg-card/90 px-3 text-xs shadow-lg backdrop-blur transition-colors hover:bg-card"
      :class="tempLevel === 'bad' ? 'border-red-400/60' : tempLevel === 'warn' ? 'border-amber-500/60' : 'border-foreground/10'"
      @pointerdown="down" @pointermove="move" @pointerup="up" @pointercancel="drag = null"
    >
      <span class="relative grid size-5 shrink-0 place-items-center">
        <svg viewBox="0 0 20 20" class="absolute inset-0 -rotate-90">
          <circle cx="10" cy="10" r="8" fill="none" stroke-width="2.5" class="stroke-foreground/10" />
          <circle
            v-if="running" cx="10" cy="10" r="8" fill="none" stroke-width="2.5" stroke-linecap="round" class="stroke-primary transition-[stroke-dashoffset] duration-700"
            :stroke-dasharray="ring.c" :stroke-dashoffset="ring.offset"
          />
        </svg>
        <Check v-if="finished && !running" class="size-3 text-emerald-600 dark:text-emerald-400" />
        <span v-else-if="!running" class="size-2 rounded-full" :class="offline ? 'bg-red-400' : llmActive ? 'animate-pulse bg-primary' : 'bg-muted-foreground/60'" />
      </span>
      <span v-if="tempLevel !== 'ok'" class="flex items-center gap-0.5 font-mono" :class="tempLevel === 'bad' ? 'text-red-600 dark:text-red-300' : 'text-amber-600 dark:text-amber-300'" data-testid="dock-temp">
        <TriangleAlert class="size-3.5" />{{ temp }}°C
      </span>
      <span class="hidden max-w-[22rem] truncate font-mono tabular-nums sm:inline" :class="running || llmActive ? 'text-foreground' : 'text-muted-foreground'" data-testid="dock-label">{{ pillLabel }}</span>
      <span v-if="running" class="font-mono tabular-nums sm:hidden">{{ jobPercent }}%</span>
    </button>

    <!-- the panel -->
    <div v-if="narrow() && open && !pinned" class="fixed inset-0 -z-10 bg-black/40" />
    <section
      v-if="open" :class="panelClass" data-testid="dock-panel"
      class="space-y-3 rounded-xl border border-foreground/10 bg-popover/95 p-3 text-xs text-popover-foreground shadow-2xl backdrop-blur"
      @pointerdown.stop
    >
      <p v-if="offline" class="text-muted-foreground">
        連不到監控資料{{ monitor.error ? `：${monitor.error}` : '' }}
      </p>
      <template v-else>
        <!-- GPU job -->
        <div class="space-y-1.5" data-testid="dock-gpu-job">
          <div class="flex items-center justify-between">
            <span class="font-medium">GPU 工作</span>
            <span class="text-muted-foreground">{{ waiting ? `排隊 ${waiting} 件` : '' }}</span>
          </div>
          <template v-if="running">
            <p class="truncate" :title="running.title">
              {{ KIND_LABEL[running.kind] ?? running.kind }}「{{ running.title }}」
            </p>
            <FillBar :percent="jobPercent" />
            <p v-if="phase" class="flex justify-between gap-2" data-testid="dock-phase">
              <span class="truncate">目前：{{ phase.label }}</span>
              <span class="shrink-0 font-mono text-muted-foreground tabular-nums">{{ phase.seconds }} 秒</span>
            </p>
            <p v-if="phaseNote || (gpuWaiting && !phase)" class="text-muted-foreground" data-testid="dock-gpu-waiting">
              {{ phaseNote || 'GPU 待命中：正在載入模型或準備資料，這段時間 GPU 使用率接近 0%，進度也會停住。' }}
            </p>
            <p class="flex justify-between font-mono text-muted-foreground tabular-nums">
              <span>{{ jobPercent }}%{{ partText ? ` · ${partText}` : '' }}{{ running.step > 0 && running.step < 1 ? ` · 這一步 ${Math.round(running.step * 100)}%` : '' }}</span>
              <span>{{ elapsed }}</span>
            </p>
          </template>
          <template v-else-if="phase">
            <p class="text-muted-foreground">
              SwarmUI 直接送出的工作（不在 H3 Studio 的排隊裡）
            </p>
            <p class="flex justify-between gap-2" data-testid="dock-phase">
              <span class="truncate">目前：{{ phase.label }}</span>
              <span class="shrink-0 font-mono text-muted-foreground tabular-nums">{{ phase.seconds }} 秒</span>
            </p>
            <p v-if="phaseNote" class="text-muted-foreground" data-testid="dock-gpu-waiting">
              {{ phaseNote }}
            </p>
          </template>
          <p v-else class="text-muted-foreground">
            {{ finished ? '剛結束一件工作，GPU 閒置' : 'GPU 閒置' }}
          </p>
        </div>

        <!-- Gemma -->
        <div class="space-y-1.5 border-t border-foreground/5 pt-2.5" data-testid="dock-llm">
          <div class="flex items-center gap-1">
            <span class="mr-auto font-medium">Gemma</span>
            <span v-for="st in LLM_STATES" :key="st.id" class="rounded px-1.5 py-0.5" :class="llm?.state === st.id ? 'bg-primary text-primary-foreground' : 'text-muted-foreground'" :data-active="llm?.state === st.id">{{ st.label }}</span>
            <span v-if="llm?.state === 'offline'" class="rounded bg-destructive/20 px-1.5 py-0.5 text-red-600 dark:text-red-300">連不到</span>
          </div>
          <template v-if="llm?.state === 'generating'">
            <div class="flex justify-between font-mono tabular-nums">
              <span>{{ n(llm.tokens_per_second, 1) }} tok/s</span>
              <span class="text-muted-foreground">{{ llm.output_tokens ?? 0 }}{{ llm.max_tokens && llm.max_tokens > 0 ? ` / ${llm.max_tokens}` : '' }} tokens</span>
            </div>
            <FillBar v-if="llm.max_tokens && llm.max_tokens > 0" :percent="(llm.output_tokens ?? 0) / llm.max_tokens * 100" />
          </template>
          <template v-else-if="llm?.state === 'reading' && llm.prompt_tokens">
            <p class="font-mono text-muted-foreground tabular-nums">
              讀取提示 {{ llm.prompt_processed ?? 0 }} / {{ llm.prompt_tokens }}
            </p>
            <FillBar :percent="(llm.prompt_processed ?? 0) / llm.prompt_tokens * 100" />
          </template>
          <Sparkline v-if="series('TokensPerSecond').some(v => v > 0)" :values="series('TokensPerSecond')" :times="times" :max="30" unit="tok/s" :digits="1" />
          <p v-else-if="llm?.state !== 'generating' && llm?.state !== 'reading'" class="text-muted-foreground">
            最近 90 秒沒有產生文字
          </p>
        </div>

        <!-- hardware -->
        <div class="grid grid-cols-2 gap-x-3 gap-y-2 border-t border-foreground/5 pt-2.5" data-testid="dock-hw">
          <div>
            <p class="flex justify-between">
              <span class="text-muted-foreground">GPU</span><span class="font-mono tabular-nums">{{ n(gpu?.load) }}%</span>
            </p>
            <Sparkline :values="series('Gpu')" :times="times" :max="100" unit="%" />
          </div>
          <div>
            <p class="flex justify-between">
              <span class="text-muted-foreground">VRAM</span><span class="font-mono tabular-nums">{{ n(gpu?.vram_used_gb, 1) }}/{{ n(gpu?.vram_total_gb, 1) }} GB</span>
            </p>
            <Sparkline :values="series('VramGB')" :times="times" :max="gpu?.vram_total_gb ?? 12" unit="GB" :digits="1" />
          </div>
          <div>
            <p class="flex justify-between">
              <span class="flex items-center gap-1 text-muted-foreground"><ThermometerSun class="size-3.5" />溫度</span>
              <span class="font-mono tabular-nums" :class="tempLevel === 'bad' ? 'text-red-600 dark:text-red-300' : tempLevel === 'warn' ? 'text-amber-600 dark:text-amber-300' : ''">{{ n(temp) }}°C</span>
            </p>
            <FillBar :percent="(temp ?? 0) / 105 * 100" />
          </div>
          <div>
            <p class="flex justify-between">
              <span class="flex items-center gap-1 text-muted-foreground"><Cpu class="size-3.5" />CPU</span><span class="font-mono tabular-nums">{{ n(s?.now.cpu?.load) }}%</span>
            </p>
            <Sparkline :values="series('Cpu')" :times="times" :max="100" unit="%" />
          </div>
        </div>
      </template>

      <div class="flex items-center justify-between border-t border-foreground/5 pt-2">
        <button type="button" class="flex items-center gap-1 text-muted-foreground hover:text-foreground" :aria-pressed="pinned" data-testid="dock-pin" @click="pinned = !pinned">
          <PinOff v-if="pinned" class="size-3.5" /><Pin v-else class="size-3.5" />{{ pinned ? '取消固定' : '固定展開' }}
        </button>
        <button type="button" class="flex items-center gap-0.5 text-primary hover:underline" data-testid="dock-full" @click="go('monitor'); if (!pinned) open = false">
          完整監控 <ChevronRight class="size-3.5" />
        </button>
      </div>
    </section>
  </div>
</template>
