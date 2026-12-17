<script setup lang="ts">
import { ChevronDown, Eye, FileText, Loader2, Plus, Sparkles, Trash2, Users } from '@lucide/vue'
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import GenJobCard from '@/components/GenJobCard.vue'
import ImageSlot from '@/components/ImageSlot.vue'
import MediaSlot from '@/components/MediaSlot.vue'
import Segmented from '@/components/Segmented.vue'
import { Button } from '@/components/ui/button'
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from '@/components/ui/collapsible'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Textarea } from '@/components/ui/textarea'
import { buildPrompt, combo, COMBOS, describe, MULTI_ROLES, problems, promptKey, REF_MODES, REF_SIZES, refreshRefJobs, refState as s, startRef, stopRefPolling, SWAP_ROLES } from '@/ref'

onMounted(refreshRefJobs)
onBeforeUnmount(stopRefPolling)

const advanced = ref(false)
const showPrompt = ref(false)
const mode = computed(() => REF_MODES.find(m => m.id === s.mode)!)
const combos = computed(() => COMBOS[s.mode].map(c => ({ id: c.id, label: c.label, hint: c.hint })))
const comboModel = computed({ get: () => s.combo[s.mode], set: v => (s.combo[s.mode] = v) })
const takesVideo = computed(() => ['swap', 'motion', 'extend'].includes(s.mode))
const roles = computed(() => s.mode === 'multi' ? MULTI_ROLES : SWAP_ROLES)
const maxPictures = computed(() => s.mode === 'voice' ? 1 : s.mode === 'motion' ? 2 : s.mode === 'extend' ? 0 : 9)
const stale = computed(() => !!s.prompt && s.promptFor !== promptKey())
const bad = computed(() => problems())
const SECONDS = [2, 3, 4, 5, 6, 8, 10].map(n => ({ id: `${n}`, label: `${n} 秒` }))
const secondsModel = computed({ get: () => `${s.seconds}`, set: v => (s.seconds = Number(v)) })

// The roles differ per mode: keep each picture's role valid.
watch(() => s.mode, (m) => {
  const valid = (m === 'multi' ? MULTI_ROLES : SWAP_ROLES).map(r => r.id)
  for (const p of s.pictures) {
    if (!valid.includes(p.role))
      p.role = valid[0]!
  }
  if (s.pictures.length > Math.max(1, maxPictures.value))
    s.pictures.splice(Math.max(1, maxPictures.value))
})

function addPicture() {
  s.pictures.push({ image: null, role: s.mode === 'multi' ? 'person' : 'face', text: '' })
}

async function preview() {
  await buildPrompt()
  showPrompt.value = true
}

// After Gemma fills the fields, build the prompt from them so the 提示詞 box is filled too.
async function look() {
  if (await describe())
    await preview()
}

const pictureLabel = (i: number) => s.mode === 'motion' ? (i === 0 ? '人物照片' : '場景（選填）') : s.mode === 'voice' ? '人物照片' : `圖 ${i + 1}`
</script>

<template>
  <div class="mx-auto flex max-w-5xl flex-col gap-5 px-4 py-6">
    <section class="space-y-4 rounded-xl border border-foreground/5 bg-card/60 p-4" data-testid="ref-form">
      <h2 class="flex items-center gap-2 text-lg font-semibold">
        <Users class="size-5 text-primary" /> 參考生成（MiniMax-H3 Ref2VA）
      </h2>
      <div class="space-y-1.5">
        <Segmented v-model="s.mode" :options="REF_MODES" testid="ref-modes" />
        <p class="text-sm text-muted-foreground" data-testid="ref-mode-hint">
          {{ mode.hint }}
        </p>
      </div>

      <!-- media -->
      <div class="flex flex-wrap gap-4">
        <div v-if="takesVideo" class="flex flex-col gap-1.5">
          <MediaSlot
            v-model="s.video" v-model:name="s.videoName" kind="video"
            :label="s.mode === 'swap' ? '原影片（要換人的）' : s.mode === 'motion' ? '動作影片' : '要延長的影片'"
            :hint="s.mode === 'extend' ? '用最後 5 秒接著拍' : `從第 ${s.start} 秒起取 ${s.seconds} 秒，裁成輸出尺寸`"
            testid="ref-video"
          />
          <div v-if="s.mode !== 'extend'" class="flex items-center gap-1.5 text-xs text-muted-foreground">
            從第 <Input v-model.number="s.start" type="number" min="0" step="0.5" class="h-7 w-16" data-testid="ref-start" /> 秒開始
          </div>
        </div>
        <MediaSlot v-if="s.mode === 'voice'" v-model="s.audio" v-model:name="s.audioName" kind="audio" label="參考聲音（2～15 秒）" hint="音色會照這段聲音；也可以直接放影片，會取它的聲音" testid="ref-audio" />
        <template v-if="maxPictures > 0">
          <div v-for="(p, i) in s.pictures" :key="i" class="flex flex-col gap-1.5" :data-testid="`ref-picture-${i}`">
            <ImageSlot v-model="p.image" :label="pictureLabel(i)" :testid="`ref-picture-slot-${i}`" />
            <select v-if="s.mode === 'swap' || s.mode === 'multi'" v-model="p.role" class="h-8 w-40 rounded-md border border-foreground/15 bg-background px-2 text-sm" :data-testid="`ref-role-${i}`">
              <option v-for="r in roles" :key="r.id" :value="r.id">
                {{ r.label }}
              </option>
            </select>
            <Input v-if="s.mode === 'multi' && p.role !== 'style'" v-model="p.text" class="h-8 w-40 text-sm" :placeholder="p.role === 'scene' ? '場景說明（選填）' : p.role === 'object' ? '這是什麼（例：紅色雨傘）' : '這個人（例：老奶奶）'" :data-testid="`ref-text-${i}`" />
            <Button v-if="s.pictures.length > 1" variant="ghost" size="xs" class="w-fit text-muted-foreground" @click="s.pictures.splice(i, 1)">
              <Trash2 /> 移除
            </Button>
          </div>
          <Button v-if="s.pictures.length < maxPictures" variant="outline" size="sm" class="self-center" data-testid="ref-add-picture" @click="addPicture">
            <Plus /> {{ s.mode === 'swap' ? '再加一張同一個人' : '加一張圖' }}
          </Button>
        </template>
      </div>

      <!-- text -->
      <div class="grid gap-3 sm:grid-cols-2">
        <div v-if="s.mode !== 'extend' && s.mode !== 'multi'" class="space-y-1.5 sm:col-span-2">
          <Label for="ref-character">{{ s.mode === 'swap' ? '新角色（照片裡的人）' : '照片裡的人' }}</Label>
          <Input id="ref-character" v-model="s.character" placeholder="例：三十多歲的男性，短黑髮，戴圓框眼鏡，穿白 T 恤" data-testid="ref-character" />
        </div>
        <template v-if="s.mode === 'swap'">
          <div class="space-y-1.5">
            <Label for="ref-who">要換掉誰（影片裡不只一個人時）</Label>
            <Input id="ref-who" v-model="s.who" placeholder="例：左邊穿藍外套的男人" data-testid="ref-who" />
          </div>
          <div class="space-y-1.5">
            <Label for="ref-others">保留不換的人（一行一個，選填）</Label>
            <Textarea id="ref-others" v-model="s.others" class="min-h-9" placeholder="例：右邊的女人" data-testid="ref-others" />
          </div>
          <label class="flex items-center gap-2 text-sm"><input v-model="s.useSound" type="checkbox" data-testid="ref-use-sound"> 讓嘴型跟著原片聲音</label>
          <label class="flex items-center gap-2 text-sm"><input v-model="s.keepSound" type="checkbox" data-testid="ref-keep-sound"> 成品放回原片聲音</label>
        </template>
        <template v-if="s.mode === 'voice'">
          <div class="space-y-1.5 sm:col-span-2">
            <Label for="ref-dialogue">台詞（中文或英文，照原文說）</Label>
            <Textarea id="ref-dialogue" v-model="s.dialogue" class="min-h-16" placeholder="例：今天的天氣真好，我們出去走走吧。" data-testid="ref-dialogue" />
          </div>
        </template>
        <div v-if="s.mode !== 'swap'" class="space-y-1.5" :class="s.mode === 'voice' ? '' : 'sm:col-span-2'">
          <Label for="ref-action">{{ s.mode === 'extend' ? '接下來發生什麼' : s.mode === 'voice' ? '動作（選填）' : '要發生什麼' }}</Label>
          <Textarea id="ref-action" v-model="s.action" class="min-h-16" :placeholder="s.mode === 'extend' ? '例：他轉身走向噴水池，坐下來' : s.mode === 'multi' ? '例：老奶奶撐著紅色雨傘走過海邊棧道' : '例：微笑看著鏡頭'" data-testid="ref-action" />
        </div>
        <div v-if="s.mode !== 'swap'" class="space-y-1.5">
          <Label for="ref-scene">場景（選填）</Label>
          <Input id="ref-scene" v-model="s.scene" :placeholder="s.mode === 'motion' ? '沒放場景圖時，用文字描述背景' : '例：黃昏的海邊'" data-testid="ref-scene" />
        </div>
        <div v-if="s.mode === 'motion' || s.mode === 'multi'" class="space-y-1.5">
          <Label for="ref-sound">聲音（選填）</Label>
          <Input id="ref-sound" v-model="s.sound" placeholder="例：海浪聲、海鷗" data-testid="ref-sound" />
        </div>
        <label v-if="s.mode === 'extend'" class="flex items-center gap-2 text-sm"><input v-model="s.join" type="checkbox" data-testid="ref-join"> 另外輸出「原片＋延長」接好的完整版</label>
      </div>
      <div class="flex flex-wrap items-center gap-2">
        <Button variant="outline" size="sm" :disabled="s.describing || s.building" data-testid="ref-describe" @click="look">
          <Loader2 v-if="s.describing || s.building" class="animate-spin" /><Eye v-else /> 讓 Gemma 看影片幫我填
        </Button>
        <span class="text-xs text-muted-foreground">中文就可以，送出前會自動翻成英文提示詞。</span>
      </div>

      <!-- settings -->
      <div class="flex flex-wrap items-center gap-3">
        <span class="w-10 text-sm text-muted-foreground">組合</span>
        <Segmented v-model="comboModel" :options="combos" testid="ref-combos" />
        <span class="text-xs text-muted-foreground" data-testid="ref-combo-hint">{{ combo().hint }}</span>
      </div>
      <div class="flex flex-wrap items-center gap-3">
        <span class="w-10 text-sm text-muted-foreground">畫面</span>
        <Segmented v-model="s.size" :options="REF_SIZES" testid="ref-size" />
      </div>
      <div class="flex flex-wrap items-center gap-3">
        <span class="w-10 text-sm text-muted-foreground">長度</span>
        <Segmented v-model="secondsModel" :options="SECONDS" testid="ref-seconds" />
        <span v-if="s.mode === 'swap' || s.mode === 'motion'" class="text-xs text-muted-foreground">不會超過原影片的長度</span>
      </div>
      <Collapsible v-model:open="advanced">
        <CollapsibleTrigger as-child>
          <Button variant="link" size="sm" class="h-6 px-0 text-muted-foreground">
            進階 <ChevronDown class="transition-transform" :class="advanced ? 'rotate-180' : ''" />
          </Button>
        </CollapsibleTrigger>
        <CollapsibleContent class="pt-2">
          <div class="space-y-1">
            <Label for="ref-seed">Seed（-1 = 隨機）</Label>
            <Input id="ref-seed" v-model.number="s.seed" type="number" class="w-32" data-testid="ref-seed" />
          </div>
        </CollapsibleContent>
      </Collapsible>

      <!-- prompt -->
      <div class="space-y-2">
        <Button variant="outline" size="sm" :disabled="s.building" data-testid="ref-preview" @click="preview">
          <Loader2 v-if="s.building" class="animate-spin" /><FileText v-else /> {{ s.prompt ? '重新產生提示詞' : '看提示詞（可修改）' }}
        </Button>
        <div v-if="showPrompt && s.prompt" class="space-y-1">
          <p v-if="stale" class="text-xs text-amber-600 dark:text-amber-300" data-testid="ref-prompt-stale">
            上面的設定改過了：送出時會用新的設定重新產生，或按「重新產生提示詞」再修改。
          </p>
          <Textarea v-model="s.prompt" class="min-h-48 font-mono text-xs" data-testid="ref-prompt" />
        </div>
      </div>

      <div class="flex flex-wrap items-center gap-3">
        <Button size="lg" :disabled="s.starting || bad.length > 0" data-testid="ref-run" @click="startRef">
          <Loader2 v-if="s.starting" class="animate-spin" /><Sparkles v-else /> 開始生成
        </Button>
        <span v-if="bad.length" class="text-xs text-amber-600 dark:text-amber-300" data-testid="ref-problems">{{ bad.join('；') }}</span>
        <span v-else class="text-xs text-muted-foreground">640×352、3 秒約 1～2.5 分鐘；剛用過別的模型要多等載入。</span>
      </div>
    </section>

    <section class="space-y-3" data-testid="ref-jobs">
      <h3 class="text-sm font-medium text-muted-foreground">
        歷史（關掉頁面也會繼續跑）
      </h3>
      <p v-if="s.loaded && !s.jobs.length" class="text-sm text-muted-foreground">
        還沒有參考生成的影片。
      </p>
      <GenJobCard v-for="j in s.jobs" :key="j.ID" :job="j" />
    </section>
  </div>
</template>
