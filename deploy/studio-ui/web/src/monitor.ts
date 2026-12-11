import type { SystemStats } from '@/api/types'
import { onBeforeUnmount, onMounted, reactive } from 'vue'
import { api } from '@/api/swarm'

/** One poller for the floating indicator, its panel and the monitor page, so a tab never asks twice.
 *  Watchers that need the 90-second history (panel open, monitor page) make it fetch everything every second;
 *  otherwise it fetches only the live values every 2 seconds. It stops while the tab is in the background. */
export const monitor = reactive({
  stats: null as SystemStats | null,
  error: '',
  /** Time of the last good answer (ms). */
  updated: 0,
})

let watchers = 0
let full = 0
let timer: number | undefined
let busy = false

async function tick(): Promise<void> {
  clearTimeout(timer)
  timer = undefined
  if (!watchers)
    return
  if (document.visibilityState === 'visible' && !busy) {
    busy = true
    try {
      const fresh = await api.systemStats(full === 0)
      // A compact answer has no history: keep the last one, so opening the panel shows curves at once.
      if (full === 0 && monitor.stats) {
        fresh.history = monitor.stats.history
        fresh.llm_requests = monitor.stats.llm_requests
        fresh.recent = monitor.stats.recent
      }
      monitor.stats = fresh
      monitor.error = ''
      monitor.updated = Date.now()
    }
    catch (e) {
      monitor.error = (e as Error).message
    }
    finally {
      busy = false
    }
  }
  timer = window.setTimeout(tick, full ? 1000 : 2000)
}

document.addEventListener('visibilitychange', () => {
  if (document.visibilityState === 'visible' && watchers)
    tick()
})

/** Starts watching while the calling component is mounted. `detailed` asks for history every second. */
export function watchStats(detailed = false): { setDetailed: (on: boolean) => void } {
  let mine = detailed
  onMounted(() => {
    watchers++
    if (mine)
      full++
    tick()
  })
  onBeforeUnmount(() => {
    watchers--
    if (mine)
      full--
  })
  return {
    setDetailed(on: boolean) {
      if (on === mine)
        return
      mine = on
      full += on ? 1 : -1
      if (on)
        tick()
    },
  }
}

export const KIND_LABEL: Record<string, string> = { storyboard: '分鏡影片', keyframes: '關鍵影格', image: '生圖', video: '生影片' }
export const PART_LABEL: Record<string, string> = { storyboard: '鏡', keyframes: '張', image: '張', video: '段' }
export const LLM_STATES = [
  { id: 'unloaded', label: '未載入' },
  { id: 'loading', label: '載入中' },
  { id: 'idle', label: '閒置' },
  { id: 'reading', label: '讀取' },
  { id: 'generating', label: '產生中' },
] as const
/** Short phase names for the pill; the panel shows the full label. */
export const PHASE_SHORT: Record<string, string> = {
  restart: '重啟 ComfyUI',
  prepare: '準備中',
  load: '讀模型檔',
  encode: '理解提示詞',
  input: '準備輸入',
  sample_load: '載入模型',
  decode: '解碼',
  upscale: '放大',
  save: '存檔',
  finishing: '存檔',
  node: '處理中',
}
/** Phases in which the GPU does not compute (or barely), so a load near 0% is expected. */
export const PHASE_GPU_IDLE = new Set(['restart', 'prepare', 'load', 'input', 'sample_load', 'save', 'finishing'])

export function phaseShort(p: { phase: string, step: number, steps: number } | null | undefined) {
  if (!p)
    return ''
  return p.phase === 'sample' ? `取樣 ${p.step}/${p.steps}` : PHASE_SHORT[p.phase] ?? '處理中'
}

/** GPU package temperature from which the indicator warns (°C), and from which it is serious. */
export const TEMP_WARN = 85
export const TEMP_BAD = 95
