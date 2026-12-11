<script setup lang="ts">
import type { JobSummary } from '@/api/types'
import { Clapperboard, Loader2 } from '@lucide/vue'
import { onMounted, onUnmounted, ref } from 'vue'
import { api } from '@/api/swarm'
import JobDialog from '@/components/JobDialog.vue'
import StatusText from '@/components/StatusText.vue'
import StepCard from '@/components/StepCard.vue'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Progress } from '@/components/ui/progress'
import { STATE_ZH } from '@/lib/time'
import { startVideo, studio } from '@/studio'

const jobs = ref<JobSummary[]>([])
let timer = 0

async function refresh() {
  try {
    jobs.value = (await api.videoJobs()).jobs.slice(0, 10)
  }
  catch {}
}

async function run() {
  if (await startVideo())
    refresh()
}

const badgeVariant = (state: string) => state === 'failed' || state === 'interrupted' ? 'destructive' : state === 'done' ? 'secondary' : state === 'running' || state === 'queued' ? 'default' : 'outline'

onMounted(() => {
  refresh()
  timer = window.setInterval(refresh, 10000)
})
onUnmounted(() => clearInterval(timer))
</script>

<template>
  <StepCard :n="4" title="影片">
    <div class="flex flex-wrap items-center gap-3">
      <Button size="lg" class="px-5" data-testid="run" :disabled="studio.starting" @click="run">
        <Loader2 v-if="studio.starting" class="animate-spin" /><Clapperboard v-else /> 開始製作影片
      </Button>
      <StatusText :status="studio.runStatus" testid="run-status" />
    </div>
    <div class="flex flex-col gap-2" data-testid="jobs">
      <button
        v-for="job in jobs" :key="job.id" type="button"
        class="flex items-center gap-3 rounded-lg border border-foreground/5 bg-background/40 px-3 py-2.5 text-left transition-colors hover:border-primary/60"
        @click="studio.dialogJob = job.id"
      >
        <Badge :variant="badgeVariant(job.state)" class="shrink-0">
          {{ STATE_ZH[job.state] ?? job.state }}
        </Badge>
        <span class="min-w-0 flex-1 truncate text-sm" :title="job.id">{{ job.title || job.id }}</span>
        <Progress :model-value="job.total ? job.done / job.total * 100 : 0" class="hidden w-28 sm:block" />
        <span class="w-12 text-right text-xs text-muted-foreground">{{ job.done }}/{{ job.total }}</span>
      </button>
      <p v-if="!jobs.length" class="text-sm text-muted-foreground">
        還沒有影片工作。
      </p>
    </div>
    <JobDialog @changed="refresh" />
  </StepCard>
</template>
