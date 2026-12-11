<script setup lang="ts">
import type { VideoJob } from '@/api/types'
import { Download, Square } from '@lucide/vue'
import { computed, onUnmounted, ref, watch } from 'vue'
import { api } from '@/api/swarm'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Progress } from '@/components/ui/progress'
import { videoProgress } from '@/lib/time'
import { studio } from '@/studio'

const emit = defineEmits<{ changed: [] }>()
const job = ref<VideoJob | null>(null)
let timer = 0

const open = computed({
  get: () => !!studio.dialogJob,
  set: (v) => {
    if (!v)
      studio.dialogJob = null
  },
})
const rows = computed(() => job.value ? videoProgress(job.value) : [])
const active = computed(() => job.value?.State === 'running' || job.value?.State === 'queued')

async function load() {
  const id = studio.dialogJob
  if (!id)
    return
  try {
    const j = (await api.videoJob(id)).job
    if (studio.dialogJob === id)
      job.value = j
  }
  catch {}
}

async function cancel() {
  if (!job.value)
    return
  await api.videoCancel(job.value.ID).catch(() => {})
  emit('changed')
  load()
}

watch(() => studio.dialogJob, (id) => {
  clearInterval(timer)
  job.value = null
  if (id) {
    load()
    timer = window.setInterval(load, 3000)
  }
})
onUnmounted(() => clearInterval(timer))
</script>

<template>
  <Dialog v-model:open="open">
    <DialogContent class="max-h-[88vh] overflow-y-auto sm:max-w-2xl" data-testid="job-dialog">
      <DialogHeader>
        <DialogTitle class="pr-6 leading-snug">
          {{ job?.Title || job?.ID || '讀取中…' }}
        </DialogTitle>
        <DialogDescription v-if="job">
          {{ job.Clips.length }}/{{ job.Shots.length }} 鏡完成{{ job.UsesKeyframes ? '｜關鍵影格模式' : '' }}
        </DialogDescription>
      </DialogHeader>
      <template v-if="job">
        <Progress :model-value="job.Shots.length ? job.Clips.length / job.Shots.length * 100 : 0" />
        <dl class="grid grid-cols-[6.5rem_1fr] gap-x-3 gap-y-1.5 text-sm" data-testid="job-progress">
          <template v-for="[k, v] in rows" :key="k">
            <dt class="text-muted-foreground">
              {{ k }}
            </dt>
            <dd :class="k === '錯誤' && 'text-destructive'">
              {{ v }}
            </dd>
          </template>
        </dl>
        <Button v-if="active" variant="destructive" class="w-fit" @click="cancel">
          <Square /> 停止這個工作（目前這一鏡跑完後停止）
        </Button>
        <!-- key on the URL: the 3 s refresh must not restart a video being watched -->
        <video v-if="job.Final" :key="job.Final" :src="job.Final" controls preload="metadata" class="w-full rounded-lg bg-black" data-testid="final-video" />
        <Button v-if="job.Final" as="a" :href="job.Final" download variant="outline" class="w-fit">
          <Download /> 下載影片
        </Button>
        <details class="text-sm">
          <summary class="cursor-pointer text-muted-foreground">
            工作紀錄
          </summary>
          <pre class="mt-2 max-h-56 overflow-auto rounded-md bg-background/60 p-3 text-xs whitespace-pre-wrap text-muted-foreground">{{ job.Log.slice(-20).join('\n') }}</pre>
        </details>
      </template>
    </DialogContent>
  </Dialog>
</template>
