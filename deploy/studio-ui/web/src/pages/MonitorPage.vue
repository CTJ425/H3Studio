<script setup lang="ts">
import type { SystemStats } from '@/api/types'
import { Activity, Pause, Play } from '@lucide/vue'
import { computed, ref, watch } from 'vue'
import FillBar from '@/components/FillBar.vue'
import Sparkline from '@/components/Sparkline.vue'
import StatTile from '@/components/StatTile.vue'
import { Button } from '@/components/ui/button'
import { fmt } from '@/lib/time'
import { monitor, watchStats, PHASE_GPU_IDLE } from '@/monitor'

const frozen = ref(false)
watchStats(true)
/** What is shown: the live data, or what it was when 暫停 was pressed. */
const stats = ref<SystemStats | null>(monitor.stats)
watch(() => monitor.stats, (s) => {
  if (!frozen.value)
    stats.value = s
})
const error = computed(() => monitor.error)

const now = computed(() => stats.value?.now)
const hist = computed(() => stats.value?.history ?? [])
const times = computed(() => hist.value.map(s => s.T))
const series = (key: keyof SystemStats['history'][number]) => hist.value.map(s => Number(s[key]) || 0)
const gpu = computed(() => now.value?.gpu)
const llm = computed(() => now.value?.llm)

const LLM_STATES = [
  { id: 'unloaded', label: '未載入' },
  { id: 'loading', label: '載入中' },
  { id: 'idle', label: '閒置' },
  { id: 'reading', label: '讀取提示' },
  { id: 'generating', label: '產生中' },
] as const
const llmPercent = computed(() => {
  const l = llm.value
  if (!l || l.state !== 'generating' || !l.max_tokens || l.max_tokens < 0)
    return null
  return Math.round((l.output_tokens ?? 0) / l.max_tokens * 100)
})
const readPercent = computed(() => {
  const l = llm.value
  return l?.state === 'reading' && l.prompt_tokens ? Math.round((l.prompt_processed ?? 0) / l.prompt_tokens * 100) : null
})
const ctxPercent = computed(() => llm.value?.ctx_total ? Math.round((llm.value.ctx_used ?? 0) / llm.value.ctx_total * 100) : 0)
const running = computed(() => stats.value?.queue.find(q => q.started))
const waiting = computed(() => stats.value?.queue.filter(q => !q.started) ?? [])
const KIND: Record<string, string> = { storyboard: '分鏡影片', keyframes: '關鍵影格', image: '生圖', video: '生影片' }
const STATE: Record<string, string> = { queued: '排隊', running: '執行中', done: '完成', failed: '失敗', cancelled: '已停止', interrupted: '中斷' }
const headline = computed(() => {
  const parts: string[] = []
  parts.push(running.value ? `GPU：${KIND[running.value.kind] ?? running.value.kind}「${running.value.title}」${Math.round(running.value.percent * 100)}%${waiting.value.length ? `，另有 ${waiting.value.length} 件排隊` : ''}` : 'GPU：閒置')
  const l = llm.value
  if (l)
    parts.push(`Gemma：${LLM_STATES.find(s => s.id === l.state)?.label ?? '連不到'}${llmPercent.value !== null ? ` · ${llmPercent.value}%` : ''}`)
  return parts.join('　')
})
const tempTone = (c?: number) => c === undefined ? undefined : c >= 95 ? 'bad' : c >= 85 ? 'warn' : 'ok'
const since = (iso: string | null) => iso ? fmt(Math.max(0, (Date.now() - Date.parse(iso)) / 1000)) : ''
const clock = (iso: string) => new Date(iso).toLocaleTimeString('zh-TW', { hour12: false })
const n = (v: number | undefined, d = 0) => v === undefined || v === null ? '—' : v.toFixed(d)
</script>

<template>
  <div class="mx-auto flex max-w-6xl flex-col gap-4 px-4 py-6" data-testid="monitor">
    <div class="flex flex-wrap items-center gap-3">
      <h2 class="flex items-center gap-2 text-lg font-semibold">
        <Activity class="size-5 text-primary" /> 系統監控
      </h2>
      <span class="text-sm text-muted-foreground" data-testid="mon-headline">{{ headline }}</span>
      <div class="flex-1" />
      <span v-if="error" class="text-xs text-destructive">讀取失敗：{{ error }}</span>
      <span class="flex items-center gap-1.5 text-xs" :class="frozen ? 'text-muted-foreground' : 'text-emerald-600 dark:text-emerald-400'">
        <span class="size-2 rounded-full" :class="frozen ? 'bg-muted-foreground' : 'animate-pulse bg-emerald-400'" />{{ frozen ? '已暫停' : '即時' }}
      </span>
      <Button variant="outline" size="sm" data-testid="mon-freeze" @click="frozen = !frozen">
        <Play v-if="frozen" /><Pause v-else /> {{ frozen ? '繼續' : '暫停' }}
      </Button>
    </div>

    <p v-if="!stats" class="text-sm text-muted-foreground">
      讀取中…
    </p>
    <template v-else>
      <!-- LLM state -->
      <section class="space-y-2 rounded-xl border border-foreground/5 bg-card/60 p-3" data-testid="mon-llm">
        <div class="flex flex-wrap items-center gap-2 text-sm">
          <span class="font-medium">Gemma（llama.cpp）</span>
          <span class="truncate font-mono text-xs text-muted-foreground">{{ llm?.model ?? '' }}</span>
          <div class="flex-1" />
          <span v-for="s in LLM_STATES" :key="s.id" class="rounded-md px-2 py-0.5 text-xs" :class="llm?.state === s.id ? 'bg-primary text-primary-foreground' : 'text-muted-foreground'" :data-active="llm?.state === s.id">{{ s.label }}</span>
          <span v-if="llm?.state === 'offline'" class="rounded-md bg-destructive/20 px-2 py-0.5 text-xs text-red-600 dark:text-red-300">連不到</span>
        </div>
        <div v-if="llmPercent !== null" class="space-y-1">
          <div class="flex justify-between text-xs text-muted-foreground">
            <span>產生中</span><span class="font-mono">{{ llm?.output_tokens }} / {{ llm?.max_tokens }} tokens · {{ llmPercent }}%</span>
          </div>
          <FillBar :percent="llmPercent" />
        </div>
        <div v-else-if="readPercent !== null" class="space-y-1">
          <div class="flex justify-between text-xs text-muted-foreground">
            <span>讀取提示</span><span class="font-mono">{{ llm?.prompt_processed }} / {{ llm?.prompt_tokens }} tokens · {{ readPercent }}%</span>
          </div>
          <FillBar :percent="readPercent" />
        </div>
        <div class="space-y-1">
          <div class="flex justify-between text-xs text-muted-foreground">
            <span>上下文</span><span class="font-mono">{{ llm?.ctx_used ?? 0 }} / {{ llm?.ctx_total ?? '—' }} · {{ ctxPercent }}%</span>
          </div>
          <FillBar :percent="ctxPercent" />
        </div>
      </section>

      <!-- tiles -->
      <div class="grid grid-cols-2 gap-3 md:grid-cols-4">
        <StatTile title="Gemma 速度" :value="`${n(llm?.tokens_per_second, 1)} tok/s`" :sub="llm?.state === 'generating' ? '現在' : '產生時才有數字'" testid="tile-speed">
          <Sparkline :values="series('TokensPerSecond')" :times="times" :max="30" unit="tok/s" :digits="1" />
        </StatTile>
        <StatTile title="GPU 負載" :value="`${n(gpu?.load)} %`" :sub="!gpu ? '找不到 GPU' : stats?.comfy ? `目前：${stats.comfy.label}${(gpu.load ?? 0) < 5 && PHASE_GPU_IDLE.has(stats.comfy.phase) ? '（不需 GPU 運算）' : ''}` : running && (gpu.load ?? 0) < 5 ? '有工作，但 GPU 待命：載入模型中' : `${gpu.name} · ${gpu.freq_mhz} / ${gpu.freq_max_mhz} MHz`" testid="tile-gpu">
          <Sparkline :values="series('Gpu')" :times="times" :max="100" unit="%" />
        </StatTile>
        <StatTile title="VRAM" :value="gpu ? `${n(gpu.vram_used_gb, 1)} / ${n(gpu.vram_total_gb, 1)} GB` : '—'" sub="ComfyUI 佔用" testid="tile-vram">
          <Sparkline :values="series('VramGB')" :times="times" :max="gpu?.vram_total_gb ?? 12" unit="GB" :digits="1" />
        </StatTile>
        <StatTile title="GPU 溫度" :value="`${n(gpu?.temp_pkg)} °C`" :sub="`顯存 ${n(gpu?.temp_vram)} °C · 風扇 ${gpu?.fan_rpm ?? '—'} rpm`" :tone="tempTone(gpu?.temp_pkg)" testid="tile-temp">
          <FillBar :percent="(gpu?.temp_pkg ?? 0) / 105 * 100" />
        </StatTile>
        <StatTile title="GPU 功耗" :value="`${n(gpu?.power_w)} W`" :sub="gpu?.power_cap_w ? `上限 ${gpu.power_cap_w} W` : ''" testid="tile-power">
          <Sparkline :values="series('PowerW')" :times="times" :max="gpu?.power_cap_w ?? 200" unit="W" />
        </StatTile>
        <StatTile title="CPU" :value="`${n(now?.cpu?.load)} %`" :sub="now?.cpu ? `${now.cpu.cores} 核 · ${now.cpu.threads} 執行緒` : ''" testid="tile-cpu">
          <Sparkline :values="series('Cpu')" :times="times" :max="100" unit="%" />
        </StatTile>
        <StatTile title="記憶體" :value="now?.ram ? `${now.ram.used_gb} / ${now.ram.total_gb} GB` : '—'" sub="Gemma 載入時約佔 17～21 GB" testid="tile-ram">
          <FillBar :percent="now?.ram ? now.ram.used_gb / now.ram.total_gb * 100 : 0" />
        </StatTile>
        <StatTile title="磁碟讀取" :value="`${n(now?.disk?.read_mbs, 1)} MB/s`" :sub="`寫入 ${n(now?.disk?.write_mbs, 1)} MB/s`" testid="tile-disk">
          <Sparkline :values="series('DiskReadMBs')" :times="times" :max="Math.max(50, ...series('DiskReadMBs'))" unit="MB/s" :digits="1" />
        </StatTile>
      </div>

      <div class="grid gap-3 md:grid-cols-2">
        <!-- GPU queue and recent jobs -->
        <section class="rounded-xl border border-foreground/5 bg-card/60 p-3" data-testid="mon-jobs">
          <h3 class="mb-2 text-sm font-medium">
            GPU 工作
          </h3>
          <table class="w-full text-left text-xs">
            <thead class="text-muted-foreground">
              <tr><th class="py-1 font-normal">類型</th><th class="font-normal">內容</th><th class="font-normal">狀態</th><th class="text-right font-normal">進度／時間</th></tr>
            </thead>
            <tbody>
              <tr v-for="q in waiting" :key="`q${q.id}`" class="border-t border-foreground/5">
                <td class="py-1">{{ KIND[q.kind] ?? q.kind }}</td><td class="max-w-48 truncate">{{ q.title }}</td><td class="text-amber-600 dark:text-amber-300">排隊</td><td class="text-right font-mono">{{ since(q.queued) }}</td>
              </tr>
              <tr v-for="r in stats.recent" :key="r.id" class="border-t border-foreground/5">
                <td class="py-1">{{ KIND[r.kind] ?? r.kind }}</td>
                <td class="max-w-48 truncate" :title="r.title">{{ r.title }}</td>
                <td :class="r.state === 'running' ? 'text-emerald-600 dark:text-emerald-400' : r.state === 'failed' || r.state === 'interrupted' ? 'text-red-600 dark:text-red-300' : 'text-muted-foreground'">{{ STATE[r.state] ?? r.state }}</td>
                <td class="text-right font-mono">{{ r.progress }}{{ r.seconds ? ` · ${fmt(Number(r.seconds))}` : '' }}</td>
              </tr>
              <tr v-if="!stats.recent.length && !waiting.length">
                <td colspan="4" class="py-2 text-muted-foreground">還沒有工作</td>
              </tr>
            </tbody>
          </table>
        </section>
        <!-- LLM requests -->
        <section class="rounded-xl border border-foreground/5 bg-card/60 p-3" data-testid="mon-requests">
          <h3 class="mb-2 text-sm font-medium">
            Gemma 最近的請求
          </h3>
          <table class="w-full text-left text-xs">
            <thead class="text-muted-foreground">
              <tr><th class="py-1 font-normal">時間</th><th class="text-right font-normal">提示</th><th class="text-right font-normal">輸出</th><th class="text-right font-normal">tok/s</th><th class="text-right font-normal">耗時</th></tr>
            </thead>
            <tbody class="font-mono">
              <tr v-for="(r, i) in stats.llm_requests" :key="i" class="border-t border-foreground/5">
                <td class="py-1">{{ clock(r.Time) }}</td><td class="text-right">{{ r.PromptTokens }}</td><td class="text-right">{{ r.OutputTokens }}</td><td class="text-right">{{ r.TokensPerSecond || '—' }}</td><td class="text-right">{{ r.Seconds }} s</td>
              </tr>
              <tr v-if="!stats.llm_requests.length">
                <td colspan="5" class="py-2 font-sans text-muted-foreground">開著這頁之後的請求會列在這裡</td>
              </tr>
            </tbody>
          </table>
        </section>
      </div>
      <p class="text-xs text-muted-foreground">
        每秒更新，曲線是最近 90 秒，滑鼠移到長條上可看那一秒的數值。GPU 負載與 VRAM 來自 xe 驅動的計數器（ComfyUI 的用量）；請求數字以每秒取樣估算。
      </p>
    </template>
  </div>
</template>
