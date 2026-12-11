<script setup lang="ts">
import type { ThemeMode } from '@/theme'
import { Moon, Sun, SunMoon } from '@lucide/vue'
import { computed } from 'vue'
import { Button } from '@/components/ui/button'
import { DropdownMenu, DropdownMenuContent, DropdownMenuLabel, DropdownMenuRadioGroup, DropdownMenuRadioItem, DropdownMenuSeparator, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { setTheme, themeMode } from '@/theme'

const OPTIONS = [
  { id: 'light', label: '淺色', icon: Sun },
  { id: 'dark', label: '深色', icon: Moon },
  { id: 'auto', label: '自動（跟隨系統）', icon: SunMoon },
] as const
const current = computed(() => OPTIONS.find(o => o.id === themeMode.value) ?? OPTIONS[1])
</script>

<template>
  <DropdownMenu>
    <DropdownMenuTrigger as-child>
      <Button variant="ghost" size="icon-sm" :title="`主題：${current.label}`" :aria-label="`主題：${current.label}`" data-testid="theme">
        <component :is="current.icon" />
      </Button>
    </DropdownMenuTrigger>
    <DropdownMenuContent align="end">
      <DropdownMenuLabel>主題</DropdownMenuLabel>
      <DropdownMenuSeparator />
      <DropdownMenuRadioGroup :model-value="themeMode" @update:model-value="v => setTheme(v as ThemeMode)">
        <DropdownMenuRadioItem v-for="o in OPTIONS" :key="o.id" :value="o.id" :data-testid="`theme-${o.id}`">
          <component :is="o.icon" class="size-4" /> {{ o.label }}
        </DropdownMenuRadioItem>
      </DropdownMenuRadioGroup>
    </DropdownMenuContent>
  </DropdownMenu>
</template>
