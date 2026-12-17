import type { GenJob } from '@/api/types'
import { reactive, watch } from 'vue'
import { toast } from 'vue-sonner'
import { api } from '@/api/swarm'

/** 參考生成 (MiniMax-H3 Ref2VA): page state (kept in the browser, without the media) and its job list. */
export type RefMode = 'swap' | 'motion' | 'multi' | 'extend' | 'voice'

export const REF_MODES: { id: RefMode, label: string, hint: string }[] = [
  { id: 'swap', label: '影片換角', hint: '把影片裡的一個人換成照片裡的人；動作、鏡頭、背景和聲音照原片。' },
  { id: 'motion', label: '動作遷移', hint: '照片裡的人照著影片的動作和運鏡做；背景換成你給的場景。' },
  { id: 'multi', label: '多參考生成', hint: '最多 9 張圖：人物、場景、物品、風格，組成一段新影片。' },
  { id: 'extend', label: '影片延長', hint: '從影片最後一刻接著往下拍，可以自動接回原片。' },
  { id: 'voice', label: '參考音色', hint: '照片裡的人用參考聲音的音色說你寫的台詞，嘴型同步。' },
]

/** Model + LoRA combinations per mode, best first (chosen with the E2E bench: identity vs the photo, motion and background kept, time). */
export interface Combo { id: string, label: string, hint: string, loras: string, steps: number }
const ACC8 = 'MiniMax-H3-Ref2VA-Acc-8Step_comfy'
const PIKA4 = 'pika_h3_flex_turbo_4step_ref2va_lite_r32'
const CHAR = 'h3_ref_char_replace_v1.3'
const FACESWAP = 'SS_FaceSwap_MiniMax_H3_REF2VA'
export const COMBOS: Record<RefMode, Combo[]> = {
  swap: [
    { id: 'acc8_edit', label: '推薦', hint: '8 步加速＋官方影片編輯寫法：像照片的程度最高（實測 0.38），約 1 分 45 秒', loras: ACC8, steps: 8 },
    { id: 'acc8_faceswap', label: '只換臉', hint: '8 步加速＋FaceSwap LoRA：背景保留最好（0.96），衣服照原片', loras: `${ACC8},${FACESWAP}`, steps: 8 },
    { id: 'acc8_char', label: '換角 LoRA', hint: '8 步加速＋換角 LoRA v1.3：可以連服裝、身材一起換（照片用途選「服裝」「身材」）', loras: `${ACC8},${CHAR}`, steps: 8 },
    { id: 'pika4_faceswap', label: '快速', hint: 'Pika 4 步＋FaceSwap：約 1 分鐘，像的程度較低（0.32）', loras: `${PIKA4},${FACESWAP}`, steps: 4 },
  ],
  motion: [
    { id: 'acc8', label: '推薦', hint: '8 步加速：較像照片（0.36），約 2 分鐘', loras: ACC8, steps: 8 },
    { id: 'pika4', label: '快速', hint: 'Pika 4 步：約 1 分鐘，較不像（0.30）', loras: PIKA4, steps: 4 },
  ],
  multi: [
    { id: 'acc8', label: '推薦', hint: '8 步加速：較像照片（0.27），約 1 分 20 秒', loras: ACC8, steps: 8 },
    { id: 'pika4', label: '快速', hint: 'Pika 4 步：約 45 秒，較不像（0.23）', loras: PIKA4, steps: 4 },
  ],
  extend: [
    { id: 'pika4', label: '推薦', hint: 'Pika 4 步：實測和 8 步一樣好（同一人 0.55、接縫 0.88），快一倍，約 55 秒', loras: PIKA4, steps: 4 },
    { id: 'acc8', label: '8 步', hint: '8 步加速，約 1 分 45 秒', loras: ACC8, steps: 8 },
  ],
  voice: [
    { id: 'acc8', label: '推薦', hint: '8 步加速：最像照片（0.80），約 1 分 10 秒', loras: ACC8, steps: 8 },
    { id: 'pika4', label: '快速', hint: 'Pika 4 步：約 45 秒（0.77）', loras: PIKA4, steps: 4 },
  ],
}

export const SWAP_ROLES = [
  { id: 'face+hair', label: '臉＋髮型' },
  { id: 'face', label: '只要臉' },
  { id: 'hair', label: '只要髮型' },
  { id: 'outfit', label: '服裝' },
  { id: 'body', label: '身材' },
  { id: 'appearance', label: '整體外觀' },
]
export const MULTI_ROLES = [
  { id: 'person', label: '人物' },
  { id: 'scene', label: '場景' },
  { id: 'object', label: '物品' },
  { id: 'style', label: '風格' },
]
export const REF_SIZES = [
  { id: '640x352', label: '640×352' },
  { id: '736x416', label: '736×416' },
  { id: '352x640', label: '直式 352×640' },
  { id: '416x736', label: '直式 416×736' },
]

export interface RefPicture { image: string | null, role: string, text: string }

export const refState = reactive({
  mode: 'swap' as RefMode,
  combo: { swap: 'acc8_edit', motion: 'acc8', multi: 'acc8', extend: 'pika4', voice: 'acc8' } as Record<RefMode, string>,
  size: '640x352',
  seconds: 3,
  seed: -1,
  /** Media is not saved in the browser (too big); text fields are. */
  video: null as string | null,
  videoName: '',
  start: 0,
  audio: null as string | null,
  audioName: '',
  pictures: [{ image: null, role: 'face+hair', text: '' }] as RefPicture[],
  character: '',
  who: '',
  others: '',
  scene: '',
  action: '',
  sound: '',
  dialogue: '',
  keepSound: true,
  useSound: true,
  join: true,
  /** The prompt shown for editing; empty = built on the server when starting. */
  prompt: '',
  promptFor: '',
  jobs: [] as GenJob[],
  loaded: false,
  starting: false,
  building: false,
  describing: false,
})

const KEY = 'h3studio.ref.v1'
const SAVED = ['mode', 'combo', 'size', 'seconds', 'seed', 'start', 'character', 'who', 'others', 'scene', 'action', 'sound', 'dialogue', 'keepSound', 'useSound', 'join'] as const

export function restoreRef(): void {
  try {
    const saved = JSON.parse(localStorage.getItem(KEY) || 'null')
    if (saved) {
      for (const k of SAVED) {
        if (saved[k] !== undefined)
          (refState as Record<string, unknown>)[k] = saved[k]
      }
      if (Array.isArray(saved.pictureRoles))
        refState.pictures = saved.pictureRoles.map((p: { role: string, text: string }) => ({ image: null, role: p.role, text: p.text }))
    }
  }
  catch {}
  watch(() => [SAVED.map(k => refState[k]), refState.pictures.map(p => [p.role, p.text])], () => {
    const data: Record<string, unknown> = Object.fromEntries(SAVED.map(k => [k, refState[k]]))
    data.pictureRoles = refState.pictures.map(p => ({ role: p.role, text: p.text }))
    try {
      localStorage.setItem(KEY, JSON.stringify(data))
    }
    catch {}
  }, { deep: true })
}

export function combo(): Combo {
  const list = COMBOS[refState.mode]
  return list.find(c => c.id === refState.combo[refState.mode]) ?? list[0]!
}

/** Pictures the current mode uses (swap/multi: all; motion: character + optional scene; voice: one). */
export function usedPictures(): RefPicture[] {
  const pics = refState.pictures.filter(p => p.image)
  if (refState.mode === 'voice')
    return pics.slice(0, 1)
  if (refState.mode === 'motion')
    return pics.slice(0, 2)
  if (refState.mode === 'extend')
    return []
  return pics.slice(0, 9)
}

export function spec(withMedia: boolean): Record<string, unknown> {
  const s = refState
  const pictures = usedPictures().map((p, i) => ({
    role: s.mode === 'motion' ? (i === 0 ? 'person' : 'scene') : s.mode === 'voice' ? 'person' : p.role,
    text: p.text,
    ...(withMedia ? { image: p.image } : {}),
  }))
  const out: Record<string, unknown> = {
    mode: s.mode,
    character: s.character,
    who: s.who,
    others: s.others,
    scene: s.scene,
    action: s.action,
    sound: s.sound,
    dialogue: s.dialogue,
    pictures,
    keep_sound: s.keepSound,
    use_sound: s.useSound,
    join: s.join,
    start: s.start,
    // The swap prompt adds the <Audio 1> line when the source sound goes in.
    has_audio: s.mode === 'swap' ? !!s.video && s.useSound : !!s.audio,
  }
  if (withMedia) {
    if (s.video && ['swap', 'motion', 'extend'].includes(s.mode))
      out.video = s.video
    if (s.audio && s.mode === 'voice')
      out.audio = s.audio
  }
  return out
}

export function problems(): string[] {
  const s = refState
  const out: string[] = []
  if (['swap', 'motion', 'extend'].includes(s.mode) && !s.video)
    out.push('需要一段影片')
  if (['swap', 'motion', 'multi', 'voice'].includes(s.mode) && !usedPictures().length)
    out.push('需要至少一張照片')
  if (s.mode === 'voice' && !s.audio)
    out.push('需要一段參考聲音（2～15 秒）')
  if (s.mode === 'voice' && !s.dialogue.trim())
    out.push('需要台詞')
  if (s.mode === 'swap' && !s.character.trim())
    out.push('請描述新角色（例如：三十多歲的男性，短黑髮，戴眼鏡）')
  return out
}

/** Fingerprint of what the prompt depends on, to tell when a shown prompt is out of date. */
export function promptKey(): string {
  return JSON.stringify([spec(false), combo().loras])
}

export async function buildPrompt(): Promise<void> {
  refState.building = true
  try {
    const d = await api.refPrompt(spec(false), combo().loras)
    refState.prompt = d.prompt
    refState.promptFor = promptKey()
  }
  catch (e) {
    toast.error(`產生提示詞失敗：${(e as Error).message}`)
  }
  finally {
    refState.building = false
  }
}

/**
 * Gemma looks at the video (or the first picture) and fills in who/where/what; when the mode has a
 * "character" field (the person in the photo), it also looks at the photo to describe them.
 * Returns true when something was described, so the page can rebuild the prompt from the new fields.
 */
export async function describe(): Promise<boolean> {
  const s = refState
  const photo = usedPictures()[0]?.image ?? null
  const media = (['swap', 'motion', 'extend'].includes(s.mode) ? s.video : null) ?? photo
  if (!media) {
    toast.error('先放一段影片或一張圖。')
    return false
  }
  s.describing = true
  try {
    const d = (await api.refDescribe(media)).description
    if (s.mode === 'swap') {
      const people = d.people ?? []
      if (!s.who && people.length > 1)
        s.who = people[0]!.where
      if (!s.others && people.length > 1)
        s.others = people.slice(1).map(p => `${p.where}: ${p.looks}`).join('\n')
    }
    if (s.mode === 'motion' || s.mode === 'extend' || s.mode === 'multi')
      s.action = s.action || d.action_zh
    if (s.mode !== 'swap')
      s.scene = s.scene || d.scene_zh
    // The new character is the person in the photo, not in the video.
    let who = ''
    if (['swap', 'motion', 'voice'].includes(s.mode) && !s.character.trim() && photo) {
      who = media === photo ? d.people_zh : (await api.refDescribe(photo)).description.people_zh
      s.character = who
    }
    toast.success(`Gemma 看完了：${who || d.people_zh || d.scene_zh}`.slice(0, 120))
    return true
  }
  catch (e) {
    toast.error(`Gemma 描述失敗：${(e as Error).message}`)
    return false
  }
  finally {
    s.describing = false
  }
}

let timer: number | undefined
const ACTIVE = ['queued', 'running']

export async function refreshRefJobs(): Promise<void> {
  clearTimeout(timer)
  try {
    const before = new Map(refState.jobs.map(j => [j.ID, j.State]))
    refState.jobs = (await api.genJobs('video', 'h3-ref2va')).jobs
    refState.loaded = true
    for (const j of refState.jobs) {
      const was = before.get(j.ID)
      if (was && ACTIVE.includes(was) && j.State === 'done')
        toast.success(`完成：${j.Title}`)
      else if (was && ACTIVE.includes(was) && j.State === 'failed')
        toast.error(`失敗：${j.Title}`)
    }
  }
  catch (e) {
    refState.loaded = true
    toast.error(`讀不到工作清單：${(e as Error).message}`)
  }
  timer = window.setTimeout(refreshRefJobs, refState.jobs.some(j => ACTIVE.includes(j.State)) ? 3000 : 20000)
}

export function stopRefPolling(): void {
  clearTimeout(timer)
}

/** What the job list shows after the mode: the new character, or what happens. */
function titleText(): string {
  const s = refState
  return (['swap', 'motion', 'voice'].includes(s.mode) ? s.character : s.action).trim()
}

export async function startRef(): Promise<void> {
  const bad = problems()
  if (bad.length) {
    toast.error(bad.join('；'))
    return
  }
  const s = refState
  const [width, height] = s.size.split('x').map(Number)
  const c = combo()
  // A prompt the user looked at (and maybe edited) is used as is, unless the inputs changed since.
  const prompt = s.prompt && s.promptFor === promptKey() ? s.prompt : ''
  s.starting = true
  try {
    const d = await api.genStart({
      engine: 'h3-ref2va',
      prompt,
      seconds: s.seconds,
      title: `${REF_MODES.find(m => m.id === s.mode)!.label}${titleText() ? `：${titleText().slice(0, 24)}` : ''}`,
      params: { width, height, seed: s.seed, loras: c.loras || 'none', loraweights: c.loras ? c.loras.split(',').map(() => '1').join(',') : '', steps: c.steps },
      ref: { ...spec(true), auto_prompt: !prompt },
    })
    toast.success(d.position > 0 ? `已排隊：前面還有 ${d.position} 件工作` : '已開始')
  }
  catch (e) {
    toast.error(`開始失敗：${(e as Error).message}`)
  }
  finally {
    s.starting = false
  }
  refreshRefJobs()
}

export async function cancelRef(id: string): Promise<void> {
  try {
    await api.genCancel(id)
    toast.info('已要求停止')
  }
  catch (e) {
    toast.error((e as Error).message)
  }
  refreshRefJobs()
}

export async function removeRef(id: string): Promise<void> {
  try {
    await api.genRemove(id)
    refState.jobs = refState.jobs.filter(j => j.ID !== id)
  }
  catch (e) {
    toast.error((e as Error).message)
  }
}

/** Puts a finished Ref2VA job's settings (and its prompt, to edit) back into the form; the media has to be given again. */
export function reuseRef(job: GenJob): void {
  const p = job.Params as Record<string, unknown>
  const mode = (job.Ref?.mode ?? 'swap') as RefMode
  refState.mode = mode
  refState.size = `${p.width}x${p.height}`
  refState.seconds = Math.round(job.Seconds)
  refState.seed = Number(p.seed ?? -1)
  const c = COMBOS[mode].find(x => x.loras === `${p.loras ?? ''}` && x.steps === Number(p.steps))
  if (c)
    refState.combo[mode] = c.id
  refState.prompt = job.Prompt
  refState.promptFor = promptKey()
  window.scrollTo({ top: 0, behavior: 'smooth' })
  toast.info('設定和提示詞已放回表單；影片、照片要重新放。')
}

/** A generated clip as the source of a Ref2VA job (continue it, or replace someone in it). */
export function useClipForRef(url: string, mode: 'extend' | 'swap'): void {
  refState.mode = mode
  refState.video = url
  refState.videoName = url.split('/').pop() ?? ''
  location.hash = '#ref'
  toast.success(mode === 'extend' ? '已放進「影片延長」' : '已放進「影片換角」')
}
