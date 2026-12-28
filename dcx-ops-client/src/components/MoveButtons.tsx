import { ActionIcon, Group } from '@mantine/core'

interface MoveButtonsProps {
  /** The keys of the whole list, in their order. */
  keys: string[]
  /** Which one these buttons move. */
  item: string
  disabled?: boolean
  onSort: (keys: string[]) => void
}

/** Moves an entry of a list up or down. */
export function MoveButtons({ keys, item, disabled, onSort }: MoveButtonsProps) {
  const index = keys.indexOf(item)
  const move = (to: number) => onSort(keys.map((key, i) => (i === to ? item : i === index ? keys[to] : key)))
  return (
    <Group gap={0} wrap="nowrap">
      <ActionIcon size="sm" aria-label={`Move ${item} up`} disabled={disabled || index <= 0} onClick={() => move(index - 1)}>
        ↑
      </ActionIcon>
      <ActionIcon size="sm" aria-label={`Move ${item} down`} disabled={disabled || index >= keys.length - 1} onClick={() => move(index + 1)}>
        ↓
      </ActionIcon>
    </Group>
  )
}
