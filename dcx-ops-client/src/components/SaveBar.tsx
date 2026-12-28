import { Button, Group, Text } from '@mantine/core'
import type { ReactNode } from 'react'

interface SaveBarProps {
  /** Why it cannot be saved yet; "isShown": an input says the same. */
  problem?: { message: string; isShown: boolean }
  canSave: boolean
  saving: boolean
  saved?: boolean
  label?: string
  onCancel?: () => void
  /** On the left, e.g. a test button. */
  children?: ReactNode
}

/** The last line of a form: what is missing, Cancel, Save. */
export function SaveBar({ problem, canSave, saving, saved, label = 'Save', onCancel, children }: SaveBarProps) {
  return (
    <Group gap="xs">
      {children}
      <Text fz="xs" c={problem ? (problem.isShown ? 'dimmed' : 'red') : 'teal'} flex={1} ta="right" role="status" style={{ overflowWrap: 'anywhere' }}>
        {problem ? (problem.isShown ? `Before saving: ${problem.message}` : problem.message) : saved && 'Saved'}
      </Text>
      {onCancel && (
        <Button variant="default" onClick={onCancel}>
          Cancel
        </Button>
      )}
      <Button type="submit" disabled={!canSave} loading={saving}>
        {label}
      </Button>
    </Group>
  )
}
