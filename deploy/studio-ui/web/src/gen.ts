import type { GenJob } from '@/api/types'
import { reactive, watch } from 'vue'
import { toast } from 'vue-sonner'
import { api } from '@/api/swarm'
import { IMAGE_DEFAULTS, PRESETS, QWEN_SAKURA, VIDEO_BASE } from '@/lib/presets'
import { go } from '@/nav'
import { studio } from '@/studio'

export type Kind = 'image' | 'video'
export type ControlType = 'canny' | 'pose' | 'inpaint' | 'inpaint_canny'

/** Settings of the 生圖 and 生影片 pages (kept in the browser) and their job lists (from the server). */
export const gen = reactive({
  image: {
    prompt: '',
    size: '1280x704',
    count: 1,
    seed: -1,
    steps: IMAGE_DEFAULTS.steps,
    cfgscale: IMAGE_DEFAULTS.cfgscale,
    /** Reference image (data URL or one of your View URLs): keeps the same person. */
    reference: null as string | null,
  },
  video: {
    prompt: '',
    preset: 'normal',
    res: '640x352',
    seconds: '6',
    customSeconds: 12,
    seed: -1,
    /** Optional first frame, and optional last frame (needs a first frame). */
    start: null as string | null,
    end: null as string | null,
    /** Fun ControlNet: a video whose edges (canny) or body poses (pose) steer the clip. */
    control: null as string | null,
    controlName: '',
    controlType: 'canny' as ControlType,
    /** Inpaint area, "x,y,w,h" fractions of the frame. */
    controlBox: '0.3,0,0.4,1',
    controlStrength: 1,
    controlStart: 0,
  },
  jobs: { image: [] as GenJob[], video: [] as GenJob[] },
  loaded: { image: false, video: false },
  starting: { image: false, video: false },
})

const KEY = 'h3studio.gen.v1'

export function restoreGen(): void {
  try {
    const saved = JSON.parse(localStorage.getItem(KEY) || 'null')
    if (saved?.image)
      Object.assign(gen.image, saved.image)
    if (saved?.video)
      Object.assign(gen.video, saved.video)
  }
  catch {}
  watch(() => [gen.image, gen.video], () => {
    const data = { image: { ...gen.image }, video: { ...gen.video } }
    try {
      localStorage.setItem(KEY, JSON.stringify(data))
    }
    catch {
      // An uploaded image can be large: keep everything else.
      for (const part of [data.image, data.video] as Record<string, unknown>[]) {
        for (const k of ['reference', 'start', 'end', 'control']) {
          if (`${part[k] ?? ''}`.startsWith('data:'))
            part[k] = null
        }
      }
      try {
        localStorage.setItem(KEY, JSON.stringify(data))
      }
      catch {}
    }
  }, { deep: true })
}

export function clipSeconds(): number {
  return gen.video.seconds === 'custom' ? Math.min(20, Math.max(1, Number(gen.video.customSeconds) || 6)) : Number(gen.video.seconds)
}

export function size(text: string): [number, number] {
  const [w, h] = text.split('x').map(Number)
  return [w!, h!]
}

// ---------- jobs ----------

const ACTIVE = ['queued', 'running']
export const isActive = (j: GenJob) => ACTIVE.includes(j.State)

const timers: Record<Kind, number | undefined> = { image: undefined, video: undefined }

/** Refreshes one page's job list; polls every 3 s while something runs, every 20 s otherwise (as long as the page is open). */
export async function refreshJobs(kind: Kind): Promise<void> {
  clearTimeout(timers[kind])
  try {
    const before = new Map(gen.jobs[kind].map(j => [j.ID, j.State]))
    gen.jobs[kind] = (await api.genJobs(kind, kind === 'video' ? '!h3-ref2va' : '')).jobs
    gen.loaded[kind] = true
    for (const j of gen.jobs[kind]) {
      const was = before.get(j.ID)
      if (was && ACTIVE.includes(was) && j.State === 'done')
        toast.success(`${kind === 'image' ? '圖片' : '影片'}完成：${j.Title}`)
      else if (was && ACTIVE.includes(was) && j.State === 'failed')
        toast.error(`失敗：${j.Title}`)
    }
  }
  catch (e) {
    gen.loaded[kind] = true
    toast.error(`讀不到工作清單：${(e as Error).message}`)
  }
  timers[kind] = window.setTimeout(() => refreshJobs(kind), gen.jobs[kind].some(isActive) ? 3000 : 20000)
}

export function stopPolling(kind: Kind): void {
  clearTimeout(timers[kind])
}

export async function startImage(): Promise<void> {
  const g = gen.image
  if (!g.prompt.trim()) {
    toast.error('請先寫提示詞。')
    return
  }
  const [width, height] = size(g.size)
  gen.starting.image = true
  try {
    const d = await api.genStart({
      engine: 'h3-image',
      prompt: g.prompt,
      count: g.count,
      params: { ...IMAGE_DEFAULTS, steps: g.steps, cfgscale: g.cfgscale, width, height, seed: g.seed, qwenmodel: QWEN_SAKURA },
      ...(g.reference ? { image: g.reference } : {}),
    })
    toast.success(d.position > 0 ? `已排隊：前面還有 ${d.position} 件工作` : '已開始')
  }
  catch (e) {
    toast.error(`開始失敗：${(e as Error).message}`)
  }
  finally {
    gen.starting.image = false
  }
  refreshJobs('image')
}

export async function startVideo(): Promise<void> {
  const v = gen.video
  if (!v.prompt.trim()) {
    toast.error('請先寫提示詞。')
    return
  }
  if (v.end && !v.start) {
    toast.error('有結束畫面時也要有起始畫面。')
    return
  }
  const preset = PRESETS.find(p => p.id === v.preset) ?? PRESETS[0]!
  const [width, height] = size(v.res)
  gen.starting.video = true
  try {
    const d = await api.genStart({
      engine: 'h3-video',
      prompt: v.prompt,
      seconds: clipSeconds(),
      title: `${v.prompt.trim().slice(0, 30)}［${preset.label}｜${width}×${height}］`,
      params: { ...VIDEO_BASE, ...preset.params, width, height, seed: v.seed },
      ...(v.start ? { image: v.start } : {}),
      ...(v.start && v.end ? { end_image: v.end } : {}),
      ...(v.control ? { control: { video: v.control, type: v.controlType, strength: v.controlStrength, start: v.controlStart, box: v.controlBox } } : {}),
    })
    toast.success(d.position > 0 ? `已排隊：前面還有 ${d.position} 件工作` : '已開始')
  }
  catch (e) {
    toast.error(`開始失敗：${(e as Error).message}`)
  }
  finally {
    gen.starting.video = false
  }
  refreshJobs('video')
}

export async function cancelJob(kind: Kind, id: string): Promise<void> {
  try {
    await api.genCancel(id)
    toast.info('已要求停止（目前這一張或這一段跑完才會停）')
  }
  catch (e) {
    toast.error((e as Error).message)
  }
  refreshJobs(kind)
}

export async function removeJob(kind: Kind, id: string): Promise<void> {
  try {
    await api.genRemove(id)
    gen.jobs[kind] = gen.jobs[kind].filter(j => j.ID !== id)
  }
  catch (e) {
    toast.error((e as Error).message)
  }
}

/** Puts a finished job's settings back into the form. */
export function reuse(job: GenJob): void {
  const p = job.Params as Record<string, unknown>
  if (job.Kind === 'image') {
    Object.assign(gen.image, { prompt: job.Prompt, size: `${p.width}x${p.height}`, count: job.Count, seed: Number(p.seed ?? -1), steps: Number(p.steps ?? 6), cfgscale: Number(p.cfgscale ?? 1) })
  }
  else {
    const preset = PRESETS.find(x => x.params.model === p.model && x.params.loras === p.loras && x.params.loraweights === `${p.loraweights}`)
    const seconds = `${job.Seconds}`
    Object.assign(gen.video, { prompt: job.Prompt, res: `${p.width}x${p.height}`, seed: Number(p.seed ?? -1), ...(preset ? { preset: preset.id } : {}) })
    if (['4', '6', '8', '10'].includes(seconds))
      gen.video.seconds = seconds
    else
      Object.assign(gen.video, { seconds: 'custom', customSeconds: job.Seconds })
  }
  window.scrollTo({ top: 0, behavior: 'smooth' })
  toast.info(job.HasImage ? '已帶入設定（附圖不會保留，需要的話請重新選）' : '已帶入設定')
}

// ---------- using an output somewhere else ----------

export function useAsVideoStart(url: string): void {
  gen.video.start = url
  go('video')
  toast.success('已設成生影片的起始畫面')
}

export function useAsVideoEnd(url: string): void {
  gen.video.end = url
  go('video')
  toast.success('已設成生影片的結束畫面')
}

export function useAsImageReference(url: string): void {
  gen.image.reference = url
  go('image')
  toast.success('已設成生圖的參考圖')
}

export function useAsStoryboardReference(url: string): void {
  studio.board.reference = url
  toast.success('已設成分鏡的參考照片（步驟 3）')
}

/** Rough time for one output, from this kind's finished jobs of the same size (video: scaled by length). */
export function estimateSeconds(job: GenJob): number | null {
  const p = job.Params as Record<string, unknown>
  const same = gen.jobs[job.Kind].filter(j => j.ID !== job.ID && j.State === 'done' && j.Durations.length && (j.Params as Record<string, unknown>).width === p.width && (j.Params as Record<string, unknown>).height === p.height)
  if (job.Kind === 'image') {
    const times = same.flatMap(j => j.Durations.slice(1)).concat(same.flatMap(j => j.Durations.slice(0, 1)))
    return times.length ? times.slice(0, 10).reduce((a, b) => a + b, 0) / Math.min(10, times.length) : null
  }
  const rates = same.map(j => j.Durations[0]! / Math.max(1, j.Seconds))
  return rates.length ? rates.slice(0, 6).reduce((a, b) => a + b, 0) / Math.min(6, rates.length) * job.Seconds : null
}
