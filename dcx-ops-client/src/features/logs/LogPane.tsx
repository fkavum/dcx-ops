import { ActionIcon, Loader, Tooltip } from '@mantine/core'
import { useEffect, useState, type ReactNode, type Ref } from 'react'
import { api } from '../../api/client'
import type { TailInfo } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import type { LogPart } from '../../components/terminal/LogView'
import type { SearchState } from '../../components/terminal/PaneView'
import type { SearchQuery } from '../../components/terminal/pattern'
import { TerminalPane, type PaneHandle } from '../../components/TerminalPane'
import type { LogRef } from './selection'

interface LogPaneProps {
  source: LogRef
  lines: number
  title: string
  /** In front of the title: the environment. */
  tag?: ReactNode
  /** Where the log is. */
  hint: string
  /** docker puts the time in front of each line. */
  stamped: boolean
  /** A line to go to. */
  openAt?: string
  sharedQuery?: SearchQuery
  onSearch?: (state: SearchState) => void
  handle?: Ref<PaneHandle>
  onCreateAlert: (query: SearchQuery) => void
  onClose: () => void
}

/** Opens the log on the backend for as long as the pane is on screen. */
export function LogPane({ source: { project, service, environment, source }, lines, title, tag, hint, stamped, openAt, sharedQuery, onSearch, handle, onCreateAlert, onClose }: LogPaneProps) {
  const [tail, setTail] = useState<TailInfo>()
  const [error, setError] = useState<Error>()
  const [round, setRound] = useState(0)

  useEffect(() => {
    let closed = false
    const opening = api.post<TailInfo>('/logs/open', { project, service, environment, source, lines })
    opening.then(
      (info) => !closed && setTail(info),
      (e: Error) => !closed && setError(e),
    )
    return () => {
      closed = true
      // The pane stays until the new log is there: it may fill the window right now.
      setError(undefined)
      // It would end by itself, but only after a while. Gone already is fine too.
      opening.then(({ id }) => api.delete(`/tails/${id}`)).catch(() => {})
    }
  }, [project, service, environment, source, lines, round])

  const label = (
    <span title={hint}>
      {tag} {title}
    </span>
  )
  const actions = (
    <>
      <Tooltip label="Open again, e.g. after the container was replaced">
        <ActionIcon aria-label={`Reopen ${title}`} onClick={() => setRound(round + 1)}>
          ↻
        </ActionIcon>
      </Tooltip>
      <ActionIcon aria-label={`Close ${title}`} onClick={onClose}>
        ✕
      </ActionIcon>
    </>
  )

  if (tail && !error) {
    return (
      <TerminalPane
        streamId={tail.id}
        title={label}
        actions={actions}
        log={{ stamped, openAt, onCreateAlert, loadOlder: (before, count) => api.post<LogPart>('/logs/older', { project, service, environment, source, before, lines: count }) }}
        sharedQuery={sharedQuery}
        onSearch={onSearch}
        handle={handle}
      />
    )
  }
  return (
    <section className="terminal-pane">
      <div className="terminal-bar">
        {!error && <Loader size={12} />}
        <span className="terminal-title">{label}</span>
        {actions}
      </div>
      <ErrorNote error={error} />
    </section>
  )
}
