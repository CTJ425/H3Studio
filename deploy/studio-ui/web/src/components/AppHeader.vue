<script setup lang="ts">
import type { SavedStoryboard } from '@/api/types'
import { Clapperboard, FilePlus2, Film, FolderOpen, ImageIcon, MessagesSquare, Save, Users } from '@lucide/vue'
import { onMounted, ref } from 'vue'
import { toast } from 'vue-sonner'
import { api } from '@/api/swarm'
import BrandMark from '@/components/BrandMark.vue'
import ThemeToggle from '@/components/ThemeToggle.vue'
import { Button } from '@/components/ui/button'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { go, view } from '@/nav'
import { emptyBoard, setBoard, studio } from '@/studio'

const TABS = [
  { id: 'studio', label: '分鏡製作', icon: Clapperboard },
  { id: 'image', label: '生圖', icon: ImageIcon },
  { id: 'video', label: '生影片', icon: Film },
  { id: 'ref', label: '參考生成', icon: Users },
  { id: 'chat', label: '提示詞聊天', icon: MessagesSquare },
] as const
const saved = ref<SavedStoryboard[]>([])
const picked = ref<string>('')

async function loadList() {
  try {
    saved.value = (await api.listStoryboards()).storyboards
  }
  catch {}
}

async function open(name: unknown) {
  picked.value = ''
  if (typeof name !== 'string' || !name)
    return
  if (studio.board.shots.length && !confirm(`開啟「${name}」會取代目前的分鏡，確定？`))
    return
  try {
    setBoard((await api.loadStoryboard(name)).storyboard)
    toast.success(`已開啟「${name}」`)
  }
  catch (e) {
    toast.error((e as Error).message)
  }
}

async function save() {
  try {
    const d = await api.saveStoryboard(studio.board, studio.board.title)
    toast.success(`已存檔：${d.name}`)
    loadList()
  }
  catch (e) {
    toast.error(`存檔失敗：${(e as Error).message}`)
  }
}

function reset() {
  if (confirm('清空目前的故事、分鏡和影格？（已存檔的不受影響）'))
    studio.board = emptyBoard()
}

onMounted(loadList)
defineExpose({ loadList })
</script>

<template>
  <header class="sticky top-0 z-40 border-b border-foreground/5 bg-background/80 backdrop-blur">
    <div class="mx-auto flex max-w-6xl flex-wrap items-center gap-3 px-4 py-3">
      <div class="flex items-center gap-2">
        <BrandMark class="size-8 shrink-0" />
        <span class="text-lg font-semibold tracking-tight">H3 Studio</span>
      </div>
      <nav class="flex max-w-full overflow-x-auto rounded-lg bg-foreground/5 p-0.5 text-sm" data-testid="nav">
        <button
          v-for="t in TABS" :key="t.id"
          class="flex shrink-0 items-center gap-1.5 rounded-md px-3 py-1 transition-colors" :class="view === t.id ? 'bg-primary text-primary-foreground' : 'text-muted-foreground hover:text-foreground'"
          :data-testid="`nav-${t.id}`" @click="go(t.id)"
        >
          <component :is="t.icon" class="size-3.5" /> {{ t.label }}
        </button>
      </nav>
      <span class="text-xs" :class="studio.connected ? 'text-emerald-600 dark:text-emerald-400' : 'text-destructive'" data-testid="conn">
        {{ studio.connected ? '● 已連線' : studio.connectError ? `無法連到 SwarmUI：${studio.connectError}` : '連線中…' }}
      </span>
      <div class="flex-1" />
      <template v-if="view === 'studio'">
      <Select :model-value="picked" @update:model-value="open" @update:open="o => o && loadList()">
        <SelectTrigger class="w-56">
          <FolderOpen class="size-4 opacity-60" />
          <SelectValue placeholder="開啟已存的分鏡…" />
        </SelectTrigger>
        <SelectContent>
          <SelectItem v-for="s in saved" :key="s.name" :value="s.name">
            {{ s.name }}<span class="ml-2 text-xs text-muted-foreground">{{ s.modified }}</span>
          </SelectItem>
        </SelectContent>
      </Select>
      <Button variant="outline" data-testid="save" @click="save">
        <Save /> 存檔
      </Button>
      <Button variant="ghost" @click="reset">
        <FilePlus2 /> 新的
      </Button>
      </template>
      <ThemeToggle />
    </div>
  </header>
</template>
