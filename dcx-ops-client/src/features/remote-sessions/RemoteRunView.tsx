import { Button, Code, Group, Text } from '@mantine/core'
import { useEffect, useState } from 'react'
import { api } from '../../api/client'
import { isFinished } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { formatTime } from '../../components/format'
import { StateBadge } from '../../components/StateBadge'
import { TerminalPane } from '../../components/TerminalPane'
import { CopyAttachCommand } from './CopyAttachCommand'
import { InputBar } from './InputBar'
import { RunNotifyField } from './RunNotify'
import { StopSessionDialog } from './StopSessionDialog'
import { followSession, hostLabel, useRefreshSessions, useSessions } from './api'

/** One run in a screen session: what it is, stop, live log. Fills the height it is given, like JobView. */
export function RemoteRunView({ host, session }: { host: string; session: string }) {
  const list = useSessions(host)
  const refresh = useRefreshSessions()
  const [follow, setFollow] = useState({ fromStart: false, attempt: 0 })
  const [tailId, setTailId] = useState<string>()
  const [error, setError] = useState<Error>()
  const [stopping, setStopping] = useState(false)
  const [question, setQuestion] = useState<string | null>(null)
  const run = list.data?.sessions.find(({ name }) => name === session)

  useEffect(() => {
    let left = false
    let id: string | undefined
    // Closing the log leaves the run alone; it only ends the connection.
    const close = () => id && void api.delete(`/tails/${id}`).catch(() => undefined)
    followSession(host, session, follow.fromStart).then(
      (tail) => {
        id = tail.id
        if (left) close()
        else setTailId(tail.id)
      },
      (e: Error) => !left && setError(e),
    )
    return () => {
      left = true
      close()
      setTailId(undefined)
      setError(undefined)
    }
  }, [host, session, follow])

  const again = (fromStart: boolean) => setFollow(({ attempt }) => ({ fromStart, attempt: attempt + 1 }))

  return (
    <>
      <Group justify="space-between" wrap="nowrap" align="flex-start">
        <div style={{ minWidth: 0 }}>
          <Group gap="xs">
            <Text fw={600}>{run?.label.title ?? session}</Text>
            {run && <StateBadge state={run.state} exitCode={run.exitCode} />}
          </Group>
          <Text c="dimmed" fz="xs">
            {hostLabel(host)} · screen session {session}
            {run && ` · ${formatTime(run.label.startedAt)}`}
          </Text>
        </div>
        <Group gap="xs" wrap="nowrap">
          {run && !isFinished(run.state) && (
            <>
              <RunNotifyField host={host} run={run} />
              <CopyAttachCommand command={run.attachCommand} />
              <Button color="red" variant="light" style={{ flexShrink: 0 }} onClick={() => setStopping(true)}>
                Stop run
              </Button>
            </>
          )}
        </Group>
      </Group>
      <ErrorNote error={list.error} />
      <ErrorNote error={error} />
      {run && (
        <Code block mah={90} style={{ flexShrink: 0, overflow: 'auto', whiteSpace: 'pre-wrap' }}>
          {run.label.commandLine}
        </Code>
      )}
      {tailId && (
        <TerminalPane
          streamId={tailId}
          title="Log"
          onEnd={() => refresh(host)}
          onQuestion={setQuestion}
          footer={run && !isFinished(run.state) && <InputBar host={host} session={session} question={question} />}
          actions={
            <>
              <Button variant="subtle" color="gray" size="compact-xs" onClick={() => again(true)}>
                From the start
              </Button>
              <Button variant="subtle" color="gray" size="compact-xs" onClick={() => again(false)}>
                Reconnect
              </Button>
            </>
          }
        />
      )}
      <StopSessionDialog host={host} session={stopping ? session : undefined} onClose={() => setStopping(false)} />
    </>
  )
}
