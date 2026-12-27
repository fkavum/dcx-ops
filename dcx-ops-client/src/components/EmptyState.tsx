import { Stack, Text } from '@mantine/core'
import type { ReactNode } from 'react'

/** For a page or panel with nothing to show: say what belongs here and how to get it. */
export function EmptyState({ title, children }: { title: string; children?: ReactNode }) {
  return (
    <Stack align="center" gap={4} py={48}>
      <Text fw={600}>{title}</Text>
      <Text c="dimmed" fz="sm" ta="center" maw={480} component="div">
        {children}
      </Text>
    </Stack>
  )
}
