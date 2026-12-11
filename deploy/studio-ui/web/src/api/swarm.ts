import type { Engine, GenJob, JobSummary, KeyframeJob, Plan, RefDescription, SavedStoryboard, Shot, Storyboard, SystemStats, VideoJob } from './types'

/** SwarmUI API through the same-origin nginx proxy (/API/ -> 127.0.0.1:7801). Every call carries a session id. */
let sessionId: string | null = null

export async function newSession(): Promise<void> {
  const r = await fetch('/API/GetNewSession', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{}' })
  const d = await r.json()
  if (!d.session_id)
    throw new Error(d.error || '無法建立 SwarmUI 連線')
  sessionId = d.session_id
}

export async function call<T = Record<string, unknown>>(name: string, body: object = {}, retry = true): Promise<T> {
  if (!sessionId)
    await newSession()
  const r = await fetch(`/API/${name}`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ session_id: sessionId, ...body }),
  })
  const d = await r.json()
  if (d.error_id === 'invalid_session_id' && retry) {
    sessionId = null
    return call<T>(name, body, false)
  }
  if (d.error)
    throw new Error(d.error)
  return d as T
}

export interface PlanRequest {
  topic: string
  outline: string
  character: string
  style: string
  audio: string
  total_seconds: number
  shot_min: number
  shot_max: number
  model: string
}

export const api = {
  llmModels: () => call<{ models: string[], default: string }>('H3StudioLlmModels'),
  planStart: (req: PlanRequest) => call<{ plan_id: string }>('H3StudioPlanStart', req),
  planStatus: (planId: string) => call<{ plan: Plan }>('H3StudioPlanStatus', { plan_id: planId }),
  planCancel: (planId: string) => call('H3StudioPlanCancel', { plan_id: planId }),
  rewriteShot: (storyboard: Storyboard, index: number, model: string) => call<{ shot: Shot }>('H3StudioRewriteShot', { storyboard, index, model }),
  listStoryboards: () => call<{ storyboards: SavedStoryboard[] }>('H3StudioListStoryboards'),
  loadStoryboard: (name: string) => call<{ storyboard: Storyboard }>('H3StudioListStoryboards', { name }),
  saveStoryboard: (storyboard: Storyboard, name: string) => call<{ name: string }>('H3StudioSaveStoryboard', { storyboard, name }),
  keyframesStart: (body: object) => call<{ job_id: string, todo: number[] }>('H3StudioKeyframesStart', body),
  keyframesStatus: (jobId: string) => call<{ job: KeyframeJob }>('H3StudioKeyframesStatus', { job_id: jobId }),
  keyframesCancel: (jobId: string) => call('H3StudioKeyframesCancel', { job_id: jobId }),
  videoStart: (body: object) => call<{ job_id: string, shots: number }>('H3StudioStoryboardStart', body),
  videoJobs: () => call<{ jobs: JobSummary[] }>('H3StudioStoryboardStatus'),
  videoJob: (jobId: string) => call<{ job: VideoJob }>('H3StudioStoryboardStatus', { job_id: jobId }),
  engines: () => call<{ engines: Engine[] }>('H3StudioEngines'),
  genStart: (body: object) => call<{ job_id: string, position: number }>('H3StudioGenerateStart', body),
  genJobs: (kind: 'image' | 'video', engine = '') => call<{ jobs: GenJob[] }>('H3StudioGenerateStatus', { kind, engine }),
  refPrompt: (spec: object, loras: string) => call<{ prompt: string, params: Record<string, unknown> }>('H3StudioRefPrompt', { spec, loras }),
  refDescribe: (media: string) => call<{ description: RefDescription }>('H3StudioRefDescribe', { media }),
  genJob: (jobId: string) => call<{ job: GenJob }>('H3StudioGenerateStatus', { job_id: jobId }),
  genCancel: (jobId: string) => call('H3StudioGenerateCancel', { job_id: jobId }),
  genRemove: (jobId: string) => call('H3StudioGenerateRemove', { job_id: jobId }),
  systemStats: (compact = false) => call<SystemStats>('H3StudioSystemStats', { compact }),
  translate: (texts: Record<string, string>, to: 'en' | 'zh', context: string, model: string) =>
    call<{ texts: Record<string, string> }>('H3StudioTranslate', { texts, to, context, model }),
  videoCancel: (jobId: string) => call('H3StudioStoryboardCancel', { job_id: jobId }),
}
