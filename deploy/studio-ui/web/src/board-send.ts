import { toast } from 'vue-sonner'
import { go } from '@/nav'
import { addShot, fillChinese, studio } from '@/studio'

/** Where a chat prompt can go on the storyboard page. */
export const TARGETS = [
  { id: 'shot', label: '新增為一鏡', hint: '英文動作，自動補中文' },
  { id: 'topic', label: '故事主題', hint: '' },
  { id: 'character', label: '角色', hint: '' },
  { id: 'style', label: '風格', hint: '' },
  { id: 'start_frame', label: '起始畫面', hint: '' },
] as const
export type TargetId = typeof TARGETS[number]['id']

const open = { action: { label: '前往分鏡', onClick: () => go('studio') } }

/** Puts text into the storyboard; asks before replacing a field that already has something else in it. */
export function sendToStoryboard(text: string, target: TargetId): boolean {
  const value = text.trim()
  if (!value)
    return false
  if (target === 'shot') {
    addShot()
    const index = studio.board.shots.length - 1
    studio.board.shots[index]!.action = value
    fillChinese(index)
    toast.success(`已加到分鏡第 ${index + 1} 鏡，正在補中文`, open)
    return true
  }
  const label = TARGETS.find(t => t.id === target)!.label
  const old = `${studio.board[target] ?? ''}`.trim()
  if (old && old !== value && !window.confirm(`分鏡的「${label}」已經有內容，要取代嗎？`))
    return false
  studio.board[target] = value
  toast.success(`已填入分鏡的「${label}」`, open)
  return true
}
