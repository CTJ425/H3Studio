<script setup lang="ts">
import { ChevronDown, Plus, Square, Wand2 } from '@lucide/vue'
import { computed, ref } from 'vue'
import Segmented from '@/components/Segmented.vue'
import ShotCard from '@/components/ShotCard.vue'
import StatusText from '@/components/StatusText.vue'
import StepCard from '@/components/StepCard.vue'
import { Button } from '@/components/ui/button'
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from '@/components/ui/collapsible'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Textarea } from '@/components/ui/textarea'
import { LENGTHS } from '@/lib/presets'
import { addShot, cancelPlan, startPlan, studio } from '@/studio'

const more = ref(false)
const total = computed(() => studio.board.shots.reduce((a, s) => a + (Number(s.seconds) || 0), 0))

function plan() {
  if (studio.board.shots.length && !confirm('會取代目前的分鏡（和已畫的影格），確定？'))
    return
  startPlan()
}
</script>

<template>
  <StepCard :n="1" title="故事" description="寫下主題和角色，剩下的交給 Gemma 補完；每一鏡都可以再改。">
    <div class="grid gap-1.5">
      <Label for="title">標題</Label>
      <Input id="title" v-model="studio.board.title" placeholder="例如：公園裡的午後舞蹈" />
    </div>
    <div class="grid gap-1.5">
      <Label for="topic">主題（一句話也可以）</Label>
      <Textarea id="topic" v-model="studio.board.topic" rows="2" placeholder="例如：一位年輕女子在陽光公園裡跳輕快的舞" />
    </div>
    <div class="grid gap-1.5">
      <Label for="character">角色（外觀、服裝，中英文都可以）</Label>
      <Textarea id="character" v-model="studio.board.character" rows="2" placeholder="例如：二十多歲的女性，黑色長直髮，白色上衣、牛仔短褲、白球鞋" />
    </div>

    <Collapsible v-model:open="more">
      <CollapsibleTrigger as-child>
        <Button variant="link" size="sm" class="h-6 px-0 text-muted-foreground">
          <ChevronDown class="transition-transform" :class="more && 'rotate-180'" /> 大綱、風格、聲音（選填）
        </Button>
      </CollapsibleTrigger>
      <CollapsibleContent class="mt-3 grid gap-4">
        <div class="grid gap-1.5">
          <Label for="outline">大綱（一行一段，可寫「20 | 內容」指定秒數）</Label>
          <Textarea id="outline" v-model="studio.board.outline" rows="4" />
        </div>
        <div class="grid gap-4 sm:grid-cols-2">
          <div class="grid gap-1.5">
            <Label for="style">風格</Label>
            <Input id="style" v-model="studio.board.style" placeholder="例如：寫實、電影感、暖色調" />
          </div>
          <div class="grid gap-1.5">
            <Label for="audio">聲音</Label>
            <Input id="audio" v-model="studio.board.audio" placeholder="例如：輕快流行樂、鳥叫聲" />
          </div>
        </div>
        <div class="grid gap-1.5">
          <Label for="start_frame">開場畫面（第一張影格）</Label>
          <Input id="start_frame" v-model="studio.board.start_frame" />
        </div>
      </CollapsibleContent>
    </Collapsible>

    <div class="flex flex-wrap items-center gap-3">
      <span class="w-10 text-sm text-muted-foreground">長度</span>
      <Segmented v-model="studio.length" :options="LENGTHS" testid="length" />
      <Input
        v-if="studio.length === 'custom'" :model-value="studio.customSeconds" type="number" min="8" max="600" class="w-24"
        @update:model-value="v => studio.customSeconds = Number(v) || 120"
      />
      <span v-if="studio.length === 'custom'" class="text-sm text-muted-foreground">秒</span>
    </div>

    <div class="flex flex-wrap items-center gap-3">
      <Button data-testid="plan" :disabled="!!studio.planId" @click="plan">
        <Wand2 /> Gemma 補完分鏡
      </Button>
      <Button v-if="studio.planId" variant="outline" @click="cancelPlan">
        <Square /> 停止
      </Button>
      <StatusText :status="studio.planStatus" testid="plan-status" />
    </div>

    <div v-if="studio.board.shots.length" class="flex flex-col gap-2">
      <ShotCard v-for="(shot, i) in studio.board.shots" :key="i" :shot="shot" :index="i" />
    </div>
    <div class="flex items-center gap-3">
      <Button variant="outline" size="sm" @click="addShot">
        <Plus /> 加一鏡
      </Button>
      <span class="text-sm text-muted-foreground" data-testid="total">
        {{ studio.board.shots.length ? `共 ${studio.board.shots.length} 鏡，約 ${total} 秒` : '還沒有分鏡：填好主題和角色後按「Gemma 補完分鏡」。' }}
      </span>
    </div>
  </StepCard>
</template>
