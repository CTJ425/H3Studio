<script setup lang="ts">
import { onMounted, ref, watch } from 'vue'
import { api, newSession } from '@/api/swarm'
import AppHeader from '@/components/AppHeader.vue'
import KeyframeStep from '@/components/KeyframeStep.vue'
import StoryStep from '@/components/StoryStep.vue'
import StyleStep from '@/components/StyleStep.vue'
import MonitorDock from '@/components/MonitorDock.vue'
import { Toaster } from '@/components/ui/sonner'
import VideoStep from '@/components/VideoStep.vue'
import { restoreGen } from '@/gen'
import { restoreRef } from '@/ref'
import { resolvedTheme } from '@/theme'
import { view } from '@/nav'
import ChatPage from '@/pages/ChatPage.vue'
import GenImagePage from '@/pages/GenImagePage.vue'
import GenVideoPage from '@/pages/GenVideoPage.vue'
import MonitorPage from '@/pages/MonitorPage.vue'
import RefPage from '@/pages/RefPage.vue'
import { pollKeyframes, pollPlan, restore, studio } from '@/studio'
import 'vue-sonner/style.css'

restore()
restoreGen()
restoreRef()
// The chat iframe stays loaded once opened, so switching pages does not cut off a reply.
const chatOpened = ref(view.value === 'chat')
watch(view, v => v === 'chat' && (chatOpened.value = true))

onMounted(async () => {
  try {
    await newSession()
    studio.connected = true
  }
  catch (e) {
    studio.connectError = (e as Error).message
    return
  }
  try {
    const d = await api.llmModels()
    studio.llmModels = d.models
    if (!studio.llm || !d.models.includes(studio.llm))
      studio.llm = d.default
  }
  catch {}
  // Jobs started before a reload keep running on the server: pick their progress up again.
  if (studio.planId)
    pollPlan()
  if (studio.kfJob)
    pollKeyframes()
})
</script>

<template>
  <div class="min-h-screen bg-[radial-gradient(ellipse_at_top,oklch(0.9_0.07_290/0.55),transparent_60%)] dark:bg-[radial-gradient(ellipse_at_top,oklch(0.3_0.08_290/0.35),transparent_60%)]">
    <AppHeader />
    <GenImagePage v-if="view === 'image'" />
    <GenVideoPage v-if="view === 'video'" />
    <RefPage v-if="view === 'ref'" />
    <MonitorPage v-if="view === 'monitor'" />
    <ChatPage v-if="chatOpened" v-show="view === 'chat'" />
    <main v-show="view === 'studio'" class="mx-auto flex max-w-5xl flex-col gap-5 px-4 py-6">
      <StoryStep />
      <StyleStep />
      <KeyframeStep />
      <VideoStep />
      <p v-show="view === 'studio'" class="pb-6 text-center text-xs text-muted-foreground">
        H3 Studio · MiniMax-H3 on SwarmUI · 內容只在你的電腦上處理
      </p>
    </main>
    <MonitorDock v-show="view !== 'monitor'" />
    <Toaster position="top-center" rich-colors :theme="resolvedTheme" />
  </div>
</template>
