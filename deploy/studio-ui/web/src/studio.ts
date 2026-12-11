import type { Shot, Storyboard } from '@/api/types'
import type { Mode } from '@/lib/presets'
import { reactive, watch } from 'vue'
import { toast } from 'vue-sonner'
import { api } from '@/api/swarm'
import { PRESETS, VIDEO_BASE } from '@/lib/presets'
import { elapsedSince, fmt, logSeconds, STATE_ZH, translatePlanLog } from '@/lib/time'

/** All page state, kept in localStorage so a reload (or a phone going to sleep) loses nothing. */
const STORE = 'h3studio.vue.v1'

export function emptyBoard(): Storyboard {
  return { title: '', topic: '', outline: '', character: '', style: '', audio: '', start_frame: '', reference: null, keyframes: [null], shots: [] }
}

export interface Status { text: string, error: boolean }
const status = (text = '', error = false): Status => ({ text, error })

export const studio = reactive({
  connected: false,
  connectError: '',
  board: emptyBoard(),
  preset: 'normal',
  res: '640x352',
  mode: 'keyframe' as Mode,
  length: '60',
  customSeconds: 120,
  seed: -1,
  shotMin: 4,
  shotMax: 8,
  llm: '',
  llmModels: [] as string[],
  planId: null as string | null,
  planStatus: status(),
  kfJob: null as string | null,
  kfBusy: [] as number[],
  kfStatus: status(),
  runStatus: status(),
  starting: false,
  dialogJob: null as string | null,
  /** "shotIndex:field" keys whose twin is being translated right now. */
  syncing: [] as string[],
})

const PERSISTED = ['board', 'preset', 'res', 'mode', 'length', 'customSeconds', 'seed', 'shotMin', 'shotMax', 'llm', 'planId', 'kfJob'] as const

export function restore(): void {
  try {
    const saved = JSON.parse(localStorage.getItem(STORE) || 'null')
    if (!saved)
      return
    for (const key of PERSISTED) {
      if (key in saved)
        (studio as Record<string, unknown>)[key] = saved[key]
    }
    studio.board = { ...emptyBoard(), ...saved.board }
    fitKeyframes()
  }
  catch {}
}

let saveTimer = 0
watch(() => PERSISTED.map(k => studio[k]), () => {
  clearTimeout(saveTimer)
  saveTimer = window.setTimeout(() => {
    const data = Object.fromEntries(PERSISTED.map(k => [k, studio[k]]))
    try {
      localStorage.setItem(STORE, JSON.stringify(data))
    }
    catch { // a large uploaded photo can exceed the quota: keep everything else
      const ref = studio.board.reference
      data.board = { ...studio.board, reference: ref && ref.startsWith('View/') ? ref : null }
      try {
        localStorage.setItem(STORE, JSON.stringify(data))
      }
      catch {}
    }
  }, 300)
}, { deep: true })

// ---------- storyboard ----------

export function fitKeyframes(): void {
  const k = studio.board.keyframes || []
  while (k.length < studio.board.shots.length + 1)
    k.push(null)
  k.length = studio.board.shots.length + 1
  studio.board.keyframes = k
}

export function lengthSeconds(): number {
  return studio.length === 'custom' ? studio.customSeconds || 120 : Number(studio.length)
}

export function setBoard(board: Partial<Storyboard>): void {
  const shots = (board.shots || []).map(s => typeof s === 'string' ? { seconds: 6, chain: true, prompt: s } : { chain: true, ...s, seconds: Number(s.seconds) || 6 }) as Shot[]
  studio.board = { ...emptyBoard(), ...board, shots, keyframes: (board.keyframes || []).slice(0, shots.length + 1) } as Storyboard
  fitKeyframes()
  if (studio.board.keyframes.some(Boolean))
    studio.mode = 'keyframe'
}

export function addShot(): void {
  studio.board.shots.push({ seconds: 6, chain: true, scene_zh: '', action: '', camera: '', end_frame: '' })
  fitKeyframes()
}

export function removeShot(i: number): void {
  studio.board.shots.splice(i, 1)
  studio.board.keyframes.splice(i + 1, 1)
  fitKeyframes()
}

export async function rewriteShot(i: number): Promise<void> {
  try {
    const d = await api.rewriteShot(studio.board, i, studio.llm)
    studio.board.shots[i] = { chain: true, ...d.shot, seconds: d.shot.seconds || studio.board.shots[i]!.seconds }
    studio.board.keyframes[i + 1] = null // its end frame changed
  }
  catch (e) {
    toast.error(`重寫失敗：${(e as Error).message}`)
  }
}

// ---------- bilingual shot fields ----------

/** English field (what ComfyUI reads) and its Traditional Chinese twin (what the user checks). */
export const PAIRS = [
  { label: '動作', zh: 'action_zh', rows: 3 },
  { label: '鏡頭', zh: 'camera_zh', rows: 1 },
  { label: '結尾畫面（下一張關鍵影格）', zh: 'end_frame_zh', rows: 2 },
] as const
export type ZhField = typeof PAIRS[number]['zh']

/** Imported plain-text shots keep their English in 'prompt'; planner shots use 'action'. */
export function englishField(shot: Shot, zh: ZhField): string {
  if (zh === 'action_zh')
    return shot.prompt && !shot.action ? 'prompt' : 'action'
  return zh === 'camera_zh' ? 'camera' : 'end_frame'
}

/**
 * After the user edits one side, Gemma rewrites the other side so both always say the same thing.
 * side 'en': the English was edited -> update the Chinese; side 'zh': the Chinese was edited -> update the English.
 */
export async function syncPair(index: number, zh: ZhField, side: 'en' | 'zh'): Promise<void> {
  const shot = studio.board.shots[index]
  if (!shot)
    return
  const en = englishField(shot, zh)
  const source = `${(side === 'en' ? shot[en] : shot[zh]) ?? ''}`.trim()
  const target = side === 'en' ? zh : en
  if (!source) {
    shot[target] = ''
    return
  }
  const key = `${index}:${zh}`
  studio.syncing.push(key)
  try {
    const context = `Character: ${studio.board.character}. Scene: ${shot.scene_zh ?? ''}`
    const d = await api.translate({ text: source }, side === 'en' ? 'zh' : 'en', context, studio.llm)
    // Only write back if the user has not changed the source again meanwhile.
    if (studio.board.shots[index] === shot && `${(side === 'en' ? shot[en] : shot[zh]) ?? ''}`.trim() === source)
      shot[target] = d.texts.text ?? ''
    if (zh === 'end_frame_zh' && studio.board.keyframes[index + 1])
      toast.info(`第 ${index + 1} 鏡的結尾畫面改了：要讓影片照新內容走，記得在步驟 3 重畫這張影格。`)
  }
  catch (e) {
    toast.error(`第 ${index + 1} 鏡同步翻譯失敗：${(e as Error).message}`)
  }
  finally {
    studio.syncing = studio.syncing.filter(k => k !== key)
  }
}

/** Fills missing Chinese twins (older or imported storyboards) in one call. */
export async function fillChinese(index: number): Promise<void> {
  const shot = studio.board.shots[index]
  if (!shot)
    return
  const texts: Record<string, string> = {}
  for (const p of PAIRS) {
    const en = `${shot[englishField(shot, p.zh)] ?? ''}`.trim()
    if (en && !`${shot[p.zh] ?? ''}`.trim())
      texts[p.zh] = en
  }
  if (!Object.keys(texts).length)
    return
  const keys = Object.keys(texts).map(k => `${index}:${k}`)
  studio.syncing.push(...keys)
  try {
    const d = await api.translate(texts, 'zh', `Character: ${studio.board.character}`, studio.llm)
    for (const [k, v] of Object.entries(d.texts)) {
      if (!`${shot[k] ?? ''}`.trim())
        shot[k] = v
    }
  }
  catch (e) {
    toast.error(`第 ${index + 1} 鏡補中文失敗：${(e as Error).message}`)
  }
  finally {
    studio.syncing = studio.syncing.filter(k => !keys.includes(k))
  }
}

// ---------- ① planner ----------

export async function startPlan(): Promise<void> {
  const b = studio.board
  if (!b.topic.trim() && !b.outline.trim()) {
    studio.planStatus = status('請先寫主題或大綱。', true)
    return
  }
  try {
    const d = await api.planStart({
      topic: b.topic,
      outline: b.outline,
      character: b.character,
      style: b.style,
      audio: b.audio,
      total_seconds: lengthSeconds(),
      shot_min: studio.shotMin,
      shot_max: studio.shotMax,
      model: studio.llm,
    })
    studio.planId = d.plan_id
    studio.planStatus = status('開始寫分鏡（第一次載入模型約需 1 分鐘）…')
    pollPlan()
  }
  catch (e) {
    studio.planStatus = status((e as Error).message, true)
  }
}

export async function pollPlan(): Promise<void> {
  const id = studio.planId
  if (!id)
    return
  let plan
  try {
    plan = (await api.planStatus(id)).plan
  }
  catch (e) {
    if (/No such plan/i.test((e as Error).message))
      endPlan('寫分鏡中斷了（SwarmUI 重啟過），請再按一次。', true)
    else
      setTimeout(pollPlan, 5000)
    return
  }
  if (studio.planId !== id)
    return
  const last = plan.Log.at(-1) ?? ''
  if (plan.State === 'running') {
    // A long storyboard's continuity check writes nothing for several minutes: show that it is still alive.
    const t = logSeconds(last)
    const quiet = t === null ? 0 : elapsedSince(t, plan.Created)
    studio.planStatus = status(`步驟 ${plan.Step}/${plan.Steps || '?'}｜${translatePlanLog(last.slice(9) || last)}${quiet > 30 ? `（這一步已進行 ${fmt(quiet)}，Gemma 仍在寫）` : ''}`)
    setTimeout(pollPlan, 3000)
    return
  }
  if (plan.State === 'done' && plan.Storyboard) {
    const { topic, outline, reference } = studio.board
    setBoard(plan.Storyboard)
    studio.board.topic = topic
    studio.board.outline = outline
    if (reference && !studio.board.reference)
      studio.board.reference = reference
    endPlan(`完成：${plan.Storyboard.shots.length} 鏡，已存成「${plan.SavedAs}」。`)
    return
  }
  endPlan(`${STATE_ZH[plan.State] ?? plan.State}：${plan.Error || last}`, plan.State === 'failed')
}

function endPlan(text: string, error = false): void {
  studio.planId = null
  studio.planStatus = status(text, error)
}

export async function cancelPlan(): Promise<void> {
  if (studio.planId)
    await api.planCancel(studio.planId).catch(() => {})
}

// ---------- ③ reference + keyframes ----------

export function videoSize(): [number, number] {
  const [w, h] = studio.res.split('x').map(Number)
  return [w!, h!]
}

function keyframeSize(): [number, number] {
  const [w, h] = videoSize()
  return h > w ? [704, 1280] : [1280, 704]
}

/** indices: frames to draw (null = the missing ones); makeReference: only draw a reference image from the character text. */
export async function startKeyframes(indices: number[] | null, makeReference = false): Promise<void> {
  const b = studio.board
  if (!b.shots.length && !makeReference) {
    studio.kfStatus = status('分鏡是空的。', true)
    return
  }
  if (!b.character.trim()) {
    studio.kfStatus = status('請先在步驟 1 填「角色」。', true)
    return
  }
  const [width, height] = keyframeSize()
  // The API needs at least one shot even when only the reference is drawn.
  const storyboard = b.shots.length ? b : { ...b, shots: [{ seconds: 6, action: b.character, end_frame: b.character }], keyframes: [null, null] }
  const body: Record<string, unknown> = { storyboard, make_reference: makeReference, params: { width, height, qwenmodel: (PRESETS.find(p => p.id === studio.preset) ?? PRESETS[0]!).params.qwenmodel } }
  if (makeReference)
    body.indices = [-1] // an out-of-range index leaves nothing to draw but the reference
  else if (indices)
    body.indices = indices
  if (b.reference)
    body.reference = b.reference
  try {
    const d = await api.keyframesStart(body)
    studio.kfJob = d.job_id
    studio.kfBusy = d.todo || []
    studio.kfStatus = status(makeReference ? '生成參考圖中…' : `開始畫 ${studio.kfBusy.length} 張（第一張含載入模型較久，之後每張約 35 秒）…`)
    pollKeyframes()
  }
  catch (e) {
    studio.kfStatus = status((e as Error).message, true)
  }
}

export async function pollKeyframes(): Promise<void> {
  const id = studio.kfJob
  if (!id)
    return
  let job
  try {
    job = (await api.keyframesStatus(id)).job
  }
  catch (e) {
    if (/No such/i.test((e as Error).message)) {
      studio.kfJob = null
      studio.kfBusy = []
    }
    else {
      setTimeout(pollKeyframes, 5000)
    }
    return
  }
  for (const i of job.Todo) {
    if (job.Frames[i] && i < studio.board.keyframes.length)
      studio.board.keyframes[i] = job.Frames[i]!
  }
  if (job.Reference?.startsWith('View/'))
    studio.board.reference = job.Reference
  if (job.State === 'running' || job.State === 'queued') {
    studio.kfBusy = job.Todo.filter(i => !job.Frames[i] || i === job.Current)
    studio.kfStatus = status(job.State === 'queued'
      ? '排隊中（GPU 正在跑其他工作）…'
      : !job.Todo.length ? '生成參考圖中…' : `繪製中 ${job.Todo.filter(i => job.Frames[i]).length}/${job.Todo.length}`)
    setTimeout(pollKeyframes, 3000)
    return
  }
  studio.kfJob = null
  studio.kfBusy = []
  studio.kfStatus = job.State === 'done'
    ? status(job.Todo.length ? '影格畫好了。不滿意的可以單張重畫。' : '參考圖好了。')
    : status(`${STATE_ZH[job.State] ?? job.State}：${job.Error || job.Log.at(-1) || ''}`, true)
}

export async function cancelKeyframes(): Promise<void> {
  if (studio.kfJob)
    await api.keyframesCancel(studio.kfJob).catch(() => {})
}

// ---------- ④ video ----------

export async function startVideo(): Promise<string | null> {
  const b = studio.board
  if (!b.shots.length) {
    studio.runStatus = status('分鏡是空的：先完成步驟 1。', true)
    return null
  }
  if (studio.syncing.length) {
    studio.runStatus = status('還有鏡頭在同步中英翻譯，等它完成再開始（影片只讀英文）。', true)
    return null
  }
  const preset = PRESETS.find(p => p.id === studio.preset) ?? PRESETS[0]!
  const [width, height] = videoSize()
  const params = { ...VIDEO_BASE, ...preset.params, width, height, aspectratio: 'Custom', seed: studio.seed }
  const tag = `［${preset.label}｜${width}×${height}］`
  const body: Record<string, unknown> = { storyboard: b, params, chain: true, title: `${b.title || '未命名'}${tag}` }
  if (studio.mode === 'keyframe') {
    const missing = b.keyframes.filter(k => !k).length
    if (missing) {
      studio.runStatus = status(`還缺 ${missing} 張關鍵影格：先在步驟 3 畫好，或改用「直接串接」。`, true)
      return null
    }
    body.keyframes = b.keyframes
    body.title = `${b.title || '未命名'}（關鍵影格）${tag}`
  }
  else if (b.reference?.startsWith('data:image/')) {
    body.init_image = b.reference
  }
  studio.starting = true
  try {
    const d = await api.videoStart(body)
    studio.runStatus = status(`已開始：${d.shots} 鏡，${preset.label}，${width}×${height}。`)
    studio.dialogJob = d.job_id
    return d.job_id
  }
  catch (e) {
    studio.runStatus = status(`無法開始：${(e as Error).message}`, true)
    return null
  }
  finally {
    studio.starting = false
  }
}
