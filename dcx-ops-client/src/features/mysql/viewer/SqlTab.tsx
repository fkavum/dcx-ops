import { Anchor, Button, Group, Menu, Select, Text, Textarea } from '@mantine/core'
import { useLocalStorage } from '@mantine/hooks'
import { useMutation } from '@tanstack/react-query'
import { useEffect, useRef } from 'react'
import { ErrorNote } from '../../../components/ErrorNote'
import { formatTime } from '../../../components/format'
import { runSql, type ViewerServer } from './api'
import { download, isCut, toCsv, toJson } from './cells'
import { ResultGrid } from './ResultGrid'

interface HistoryEntry {
  sql: string
  database: string
  at: string
}

const KEPT = 50

/** Give it the target as key. */
export function SqlTab({ target, database, server }: { target: string; database: string; server: ViewerServer }) {
  const [sql, setSql] = useLocalStorage({ key: `dcx-ops.sql.text.${target}`, defaultValue: '', getInitialValueInEffect: false })
  const [history, setHistory] = useLocalStorage<HistoryEntry[]>({ key: `dcx-ops.sql.history.${target}`, defaultValue: [], getInitialValueInEffect: false })
  const [chosen, setLimit] = useLocalStorage({ key: 'dcx-ops.sql.limit', defaultValue: '', getInitialValueInEffect: false })
  const limits = [...new Set([server.pageSize, 1000, server.maxRows])].filter((value) => value <= server.maxRows).sort((a, b) => a - b).map(String)
  const limit = limits.includes(chosen) ? chosen : String(server.pageSize)

  const abort = useRef<AbortController>(undefined)
  const run = useMutation({
    mutationFn: (text: string) => {
      abort.current = new AbortController()
      return runSql(target, { database, sql: text, limit: Number(limit) }, abort.current.signal)
    },
  })
  useEffect(() => () => abort.current?.abort(), [])

  function start() {
    const text = sql.trim()
    if (!text || run.isPending) return
    setHistory([{ sql: text, database, at: new Date().toISOString() }, ...history.filter((entry) => entry.sql !== text || entry.database !== database)].slice(0, KEPT))
    run.mutate(text)
  }

  const result = run.data
  const save = (extension: 'csv' | 'json') => {
    const name = `${target}_${database}_${new Date().toISOString().slice(0, 19).replace(/\D/g, '')}.${extension}`
    if (result) download(name, extension === 'csv' ? 'text/csv' : 'application/json', extension === 'csv' ? toCsv(result) : toJson(result))
  }

  return (
    <>
      <Textarea
        aria-label="SQL"
        placeholder={`One statement, in ${database}: SELECT, WITH … SELECT, SHOW, DESCRIBE, EXPLAIN`}
        autosize
        minRows={5}
        maxRows={14}
        spellCheck={false}
        styles={{ input: { fontFamily: 'var(--mantine-font-family-monospace)' } }}
        value={sql}
        onChange={(event) => setSql(event.currentTarget.value)}
        onKeyDown={(event) => {
          if (event.key === 'Enter' && (event.metaKey || event.ctrlKey)) {
            event.preventDefault()
            start()
          }
        }}
      />
      <Group gap="xs">
        <Button disabled={!sql.trim()} loading={run.isPending} onClick={start} title="Ctrl or Cmd + Enter">
          Run
        </Button>
        {run.isPending && (
          <Button variant="default" onClick={() => abort.current?.abort()}>
            Stop
          </Button>
        )}
        <Select aria-label="At most" w={120} allowDeselect={false} data={limits.map((value) => ({ value, label: `${value} rows` }))} value={limit} onChange={(value) => value && setLimit(value)} />
        <Menu position="bottom-start" width={520}>
          <Menu.Target>
            <Button variant="default" disabled={history.length === 0}>
              History
            </Button>
          </Menu.Target>
          <Menu.Dropdown mah={360} style={{ overflow: 'auto' }}>
            {history.map((entry) => (
              <Menu.Item key={`${entry.database}\n${entry.sql}`} onClick={() => setSql(entry.sql)}>
                <Text fz="xs" ff="monospace" lineClamp={2}>
                  {entry.sql}
                </Text>
                <Text fz="xs" c="dimmed">
                  {entry.database} · {formatTime(entry.at)}
                </Text>
              </Menu.Item>
            ))}
            <Menu.Divider />
            <Menu.Item color="red" onClick={() => setHistory([])}>
              Clear
            </Menu.Item>
          </Menu.Dropdown>
        </Menu>
        {result && !run.isPending && (
          <Group gap="xs" ml="auto">
            <Text fz="sm" role="status">
              {result.rows.length.toLocaleString()} rows{result.more && ' (there are more)'} · {result.milliseconds} ms
            </Text>
            {result.rows.some((row) => row.some(isCut)) && (
              <Text fz="xs" c="orange">
                Some long values are cut.
              </Text>
            )}
            {(['csv', 'json'] as const).map((extension) => (
              <Anchor key={extension} component="button" type="button" fz="sm" onClick={() => save(extension)}>
                {extension.toUpperCase()}
              </Anchor>
            ))}
          </Group>
        )}
      </Group>
      <ErrorNote error={run.error} />
      {result && !run.isPending && <ResultGrid key={run.submittedAt} result={result} />}
    </>
  )
}
