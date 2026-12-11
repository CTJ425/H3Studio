import type { JobState, VideoJob } from '@/api/types'

export const STATE_ZH: Record<JobState, string> = {
  queued: '排隊中',
  running: '執行中',
  done: '完成',
  failed: '失敗',
  cancelled: '已取消',
  interrupted: '中斷',
}

export function fmt(seconds: number): string {
  return seconds >= 60 ? `${Math.floor(seconds / 60)} 分 ${Math.round(seconds % 60)} 秒` : `${Math.round(seconds)} 秒`
}

/**
 * Seconds since midnight on the server's clock. Log lines carry the server's local time ("HH:mm:ss msg");
 * the UTC offset comes from an ISO "Created" value, so elapsed times stay right in any browser time zone.
 */
export function serverDaySeconds(created?: string): number {
  const m = /([+-])(\d\d):(\d\d)$/.exec(created || '')
  const offsetMin = m ? (m[1] === '-' ? -1 : 1) * (Number(m[2]) * 60 + Number(m[3])) : -new Date().getTimezoneOffset()
  const d = new Date(Date.now() + offsetMin * 60000)
  return d.getUTCHours() * 3600 + d.getUTCMinutes() * 60 + d.getUTCSeconds()
}

export function logSeconds(line: string): number | null {
  const m = /^(\d\d):(\d\d):(\d\d)/.exec(line)
  return m ? Number(m[1]) * 3600 + Number(m[2]) * 60 + Number(m[3]) : null
}

export function elapsedSince(lineSeconds: number, created?: string): number {
  return (serverDaySeconds(created) - lineSeconds + 86400) % 86400
}

/** Planner log lines in Chinese. */
export function translatePlanLog(msg: string): string {
  return msg
    .replace(/^Expanding your outline \((\d+) segments\).*/, '依你的大綱展開（$1 段）…')
    .replace(/^Writing outline \((\d+) segments\).*/, '寫大綱（$1 段）…')
    .replace(/^Outline done.*/, '大綱完成，開始寫每一段的鏡頭…')
    .replace(/^Segment (\d+)\/(\d+): (\d+) shots.*/, '第 $1/$2 段完成（$3 鏡）')
    .replace(/^Rewriting (\d+) repeated shot.*/, '重寫 $1 個重複的鏡頭…')
    .replace(/^Rewriting (\d+) shot.*/, '修正 $1 個接不上的鏡頭…')
    .replace(/^Shot check: no problems.*/, '鏡頭檢查：沒有問題')
    .replace(/^Shot check: all problems fixed.*/, '鏡頭檢查：問題都修好了')
}

/** Current shot, elapsed time and remaining estimate from a video job's log. */
export function videoProgress(job: VideoJob): [string, string][] {
  const entries = job.Log.map(l => ({ t: logSeconds(l), msg: l.slice(9) })).filter(e => e.t !== null) as { t: number, msg: string }[]
  const times = entries.map(e => /^Shot \d+\/\d+ done in (\d+)s/.exec(e.msg)).filter(Boolean).map(m => Number(m![1]))
  // Shot 1 includes switching and loading the model (often 3-4x a normal shot): leave it out once later shots give a fair average.
  const typical = times.length > 1 ? times.slice(1) : times
  const avg = typical.length ? typical.reduce((a, b) => a + b, 0) / typical.length : 0
  const firstOnly = times.length === 1
  const rows: [string, string][] = [['狀態', STATE_ZH[job.State] ?? job.State]]
  const total = job.Shots.length
  if (job.State === 'running') {
    const i = job.Current
    const frames = job.Frames[i] || 0
    const last = entries[entries.length - 1]
    const tries = entries.filter(e => new RegExp(`^Shot ${i + 1} attempt \\d+ failed`).test(e.msg)).length
    const running = last ? elapsedSince(last.t, job.Created) : 0
    rows.push(['目前', `第 ${i + 1}/${total} 鏡${frames ? `（約 ${(frames / 24).toFixed(1)} 秒）` : ''}${tries ? `，第 ${tries + 1} 次嘗試` : ''}`])
    if (last)
      rows.push(['這一鏡已跑', fmt(running)])
    rows.push(avg
      ? ['預估剩餘', `約 ${fmt(Math.max(0, avg * (total - job.Clips.length) - running))}（${firstOnly ? `依第 1 鏡 ${fmt(avg)} 估算，第 1 鏡含載入模型，實際通常更快` : `平均每鏡 ${fmt(avg)}`}）`]
      : ['預估剩餘', '第 1 鏡含載入模型比較久，完成後會顯示'])
  }
  else if (avg) {
    rows.push(['平均每鏡', fmt(avg)])
  }
  if (job.Error)
    rows.push(['錯誤', job.Error])
  return rows
}
