import { Group, Title } from '@mantine/core'
import type { ReactNode } from 'react'

interface PageProps {
  title?: ReactNode
  /** Buttons on the right of the title. */
  actions?: ReactNode
  /** Exactly as high as the window, so a TerminalPane (or a flex child) can fill the rest. Otherwise the page scrolls. */
  fill?: boolean
  children: ReactNode
}

/** Outer frame of every section. */
export function Page({ title, actions, fill, children }: PageProps) {
  return (
    <div className={fill ? 'page fill' : 'page'}>
      {(title || actions) && (
        <Group justify="space-between" mih={30}>
          <Title order={1} fz="lg">
            {title}
          </Title>
          <Group gap="xs">{actions}</Group>
        </Group>
      )}
      {children}
    </div>
  )
}
