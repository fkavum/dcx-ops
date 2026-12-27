import { Box, Group, Paper, Text } from '@mantine/core'
import type { ReactNode } from 'react'

interface PanelProps {
  title?: ReactNode
  /** Short explanation next to the title. */
  hint?: ReactNode
  actions?: ReactNode
  /** No inner padding: for a DataTable. */
  flush?: boolean
  children: ReactNode
}

/** A bordered block with an optional title bar. */
export function Panel({ title, hint, actions, flush, children }: PanelProps) {
  return (
    <Paper withBorder style={{ overflow: 'hidden' }}>
      {(title || actions) && (
        <Group px="sm" py={6} gap="sm" mih={38} style={{ borderBottom: '1px solid var(--mantine-color-default-border)' }}>
          <Text fw={600} fz="sm">
            {title}
          </Text>
          <Text c="dimmed" fz="xs" flex={1}>
            {hint}
          </Text>
          <Group gap="xs">{actions}</Group>
        </Group>
      )}
      <Box p={flush ? 0 : 'sm'}>{children}</Box>
    </Paper>
  )
}
