import { Anchor, Badge, Box, Button, Group, Select, Switch, Text } from '@mantine/core'
import { useQueryClient } from '@tanstack/react-query'
import { useEffect, useRef, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { DataTable, type Column } from '../../../components/DataTable'
import { EmptyState } from '../../../components/EmptyState'
import { EnvironmentTag } from '../../../components/EnvironmentTag'
import { ErrorNote } from '../../../components/ErrorNote'
import { Page } from '../../../components/Page'
import { Panel } from '../../../components/Panel'
import { useTargets, type TargetInfo } from '../api'
import { useTargetChecks, useTargetGate, useTargetStates } from '../state'
import { TargetNotice, TargetOption } from '../TargetState'
import { countRows, getChecksum, useObjects, useViewerServer, type ViewerTable } from './api'
import type { Place } from './links'

type Side = 'left' | 'right'
const sides: Side[] = ['left', 'right']

/** What was asked for one table on one side. */
interface Answer {
  count?: number
  checksum?: string | null
  error?: string
}

type Verdict = 'same' | 'differs' | 'onlyLeft' | 'onlyRight' | 'sameCount' | 'unknown' | 'failed'

const AT_ONCE = 3

/** Two databases next to each other: did the dump or the restore bring everything over? */
export function ComparePage({ base, projectId }: { base: string; projectId?: string }) {
  const [params, setParams] = useSearchParams()
  const targets = useTargets()
  const place = (side: Side): Place | null => {
    const target = targets.data?.find(({ name }) => name === params.get(side))
    return target ? { target: target.name, database: params.get(`${side}Database`) ?? target.database } : null
  }
  const left = place('left')
  const right = place('right')
  useTargetChecks((targets.data ?? []).filter(({ projects }) => !projectId || projects.includes(projectId)).map(({ name }) => name))
  const gates = { left: useTargetGate(left?.target ?? null, 'browse'), right: useTargetGate(right?.target ?? null, 'browse') }
  const isBlocked = gates.left.isBlocked || gates.right.isBlocked
  const choose = (side: Side, target: string, database: string) => {
    const next = new URLSearchParams(params)
    next.set(side, target)
    next.set(`${side}Database`, database)
    setParams(next, { replace: true })
  }

  return (
    <Page
      title={
        <Group gap="xs">
          <Anchor component={Link} to={base} inherit>
            Databases
          </Anchor>
          Compare
          <Badge color="teal" variant="outline" tt="none">
            read-only
          </Badge>
        </Group>
      }
    >
      <ErrorNote error={targets.error} />
      <Group align="flex-start" grow>
        <Picker title="Left" base={base} gate={gates.left} place={left} targets={targets.data ?? []} projectId={projectId} onChange={(target, database) => choose('left', target, database)} />
        <Picker title="Right" base={base} gate={gates.right} place={right} targets={targets.data ?? []} projectId={projectId} onChange={(target, database) => choose('right', target, database)} />
      </Group>
      {left && right && isBlocked ? (
        <EmptyState title="Not compared">One of the databases cannot be used; the reason is above.</EmptyState>
      ) : left && right ? (
        <Comparison key={JSON.stringify([left, right])} base={base} left={left} right={right} />
      ) : (
        <EmptyState title="Choose two databases">For example the database a dump was taken from, and the one it was restored into.</EmptyState>
      )}
    </Page>
  )
}

interface PickerProps {
  title: string
  /** URL of the Databases page. */
  base: string
  gate: ReturnType<typeof useTargetGate>
  place: Place | null
  targets: TargetInfo[]
  projectId?: string
  onChange: (target: string, database: string) => void
}

function Picker({ title, base, gate, place, targets, projectId, onChange }: PickerProps) {
  const server = useViewerServer(place?.target ?? null, !gate.isBlocked)
  const stateOfTarget = useTargetStates()
  const target = targets.find(({ name }) => name === place?.target)
  const names = server.data?.databases.map(({ name }) => name) ?? []
  const own = targets.filter(({ projects }) => projectId && projects.includes(projectId))
  const others = targets.filter((item) => !own.includes(item))
  const options = (items: TargetInfo[]) => items.map((item) => ({ value: item.name, label: `${item.name} (${item.environment})`, disabled: !!item.browseProblem }))
  return (
    <Panel title={title} hint={target?.where} actions={target && <EnvironmentTag name={target.environment} projects={target.projects} />}>
      <Group grow align="flex-start">
        <Select
          label="Target"
          placeholder="Choose"
          searchable
          allowDeselect={false}
          data={own.length > 0 ? [{ group: 'This project', items: options(own) }, { group: 'Others', items: options(others) }] : options(others)}
          renderOption={({ option }) => <TargetOption label={option.label} entry={stateOfTarget(option.value)} />}
          value={place?.target ?? null}
          onChange={(name) => name && onChange(name, targets.find((item) => item.name === name)!.database)}
        />
        <Select
          label="Database"
          searchable
          allowDeselect={false}
          disabled={!place}
          data={place && !names.includes(place.database) ? [place.database, ...names] : names}
          value={place?.database ?? null}
          error={place && server.data && !names.includes(place.database) ? 'Not on this server' : undefined}
          onChange={(database) => database && place && onChange(place.target, database)}
        />
      </Group>
      {(gate.isBlocked || server.error) && (
        <Box mt="sm">
          <TargetNotice
            entry={gate.entry}
            base={base}
            error={gate.isBlocked ? undefined : server.error}
            onTry={() => {
              gate.tryAnyway()
              if (server.error) void server.refetch()
            }}
          />
        </Box>
      )}
    </Panel>
  )
}

interface Line {
  name: string
  left?: ViewerTable
  right?: ViewerTable
}

function Comparison({ base, left, right }: { base: string; left: Place; right: Place }) {
  const places = { left, right }
  const objects = { left: useObjects(left.target, left.database), right: useObjects(right.target, right.database) }
  const client = useQueryClient()
  const [answers, setAnswers] = useState<Record<string, Answer>>({})
  const [progress, setProgress] = useState<{ done: number; all: number }>()
  const [onlyDifferences, setOnlyDifferences] = useState(false)
  const abort = useRef<AbortController>(undefined)
  useEffect(() => () => abort.current?.abort(), [])

  const byName = new Map<string, Line>()
  for (const side of sides) {
    for (const table of objects[side].data?.tables ?? []) {
      byName.set(table.name, { ...byName.get(table.name), name: table.name, [side]: table })
    }
  }
  const lines = [...byName.values()].sort((a, b) => a.name.localeCompare(b.name))
  const keyOf = (side: Side, name: string) => `${side}/${name}`
  const answerOf = (side: Side, name: string) => answers[keyOf(side, name)] ?? {}

  async function ask(what: 'count' | 'checksum', names: Line[]) {
    const controller = new AbortController()
    abort.current = controller
    const { signal } = controller
    // Only what is on both sides: the rest differs anyway. A view has no checksum.
    const work = names
      .filter((line) => line.left && line.right && (what === 'count' || (!line.left.isView && !line.right.isView)))
      .flatMap(({ name }) => sides.map((side) => ({ side, name })))
    let done = 0
    setProgress({ done, all: work.length })
    const next = async (): Promise<void> => {
      const item = work.shift()
      if (!item || signal.aborted) return
      const { target, database } = places[item.side]
      let answer: Answer
      try {
        answer =
          what === 'count'
            ? { count: (await countRows(target, database, item.name, signal)).rows, error: undefined }
            : { checksum: (await getChecksum(target, database, item.name, signal)).checksum, error: undefined }
      } catch (e) {
        answer = { error: (e as Error).message }
      }
      if (signal.aborted) return
      setAnswers((current) => ({ ...current, [keyOf(item.side, item.name)]: { ...current[keyOf(item.side, item.name)], ...answer } }))
      setProgress((current) => current && { ...current, done: ++done })
      return next()
    }
    await Promise.all(Array.from({ length: AT_ONCE }, next))
    if (abort.current === controller) setProgress(undefined)
  }

  function verdictOf(line: Line): Verdict {
    if (!line.right) return 'onlyLeft'
    if (!line.left) return 'onlyRight'
    const [a, b] = sides.map((side) => answerOf(side, line.name))
    if (line.left.isView !== line.right.isView) return 'differs'
    if (a.count !== undefined && b.count !== undefined && a.count !== b.count) return 'differs'
    if (a.checksum && b.checksum) return a.checksum === b.checksum ? 'same' : 'differs'
    if (a.error || b.error) return 'failed'
    return a.count !== undefined && a.count === b.count ? 'sameCount' : 'unknown'
  }

  const verdicts = new Map(lines.map((line) => [line.name, verdictOf(line)]))
  const numberOf = (...wanted: Verdict[]) => [...verdicts.values()].filter((verdict) => wanted.includes(verdict)).length
  const isDifferent = (line: Line) => ['differs', 'onlyLeft', 'onlyRight', 'failed'].includes(verdicts.get(line.name)!)
  const shown = onlyDifferences ? lines.filter(isDifferent) : lines
  const isReady = !!objects.left.data && !!objects.right.data

  const columns: Column<Line>[] = [
    {
      key: 'name',
      title: 'Table',
      render: ({ name, left: a, right: b }) => (
        <Text fz="sm" fw={500}>
          {name}
          {(a ?? b)?.isView && (
            <Text span c="dimmed" fz="xs">
              {' '}
              view
            </Text>
          )}
        </Text>
      ),
    },
    ...sides.flatMap((side): Column<Line>[] => [
      {
        key: `${side}-rows`,
        title: `Rows, ${side}`,
        width: 130,
        align: 'right',
        render: (line) => {
          const table = line[side]
          const { count } = answerOf(side, line.name)
          if (!table) return <Text c="dimmed" fz="sm">not there</Text>
          return (
            <Anchor component={Link} fz="sm" to={`${base}/browse/${encodeURIComponent(places[side].target)}?${new URLSearchParams({ database: places[side].database, table: line.name })}`}>
              {count !== undefined ? count.toLocaleString() : table.rows === null ? 'open' : `~${table.rows.toLocaleString()}`}
            </Anchor>
          )
        },
      },
      {
        key: `${side}-checksum`,
        title: `Checksum, ${side}`,
        width: 130,
        align: 'right',
        render: (line) => (
          <Text fz="xs" ff="monospace">
            {answerOf(side, line.name).checksum}
          </Text>
        ),
      },
    ]),
    {
      key: 'verdict',
      title: 'Result',
      width: 180,
      render: (line) => {
        const { label, color } = labels[verdicts.get(line.name)!]
        const error = sides.map((side) => answerOf(side, line.name).error).find(Boolean)
        return (
          <>
            {label && <Badge color={color} tt="none">{label}</Badge>}
            {error && (
              <Text c="red" fz="xs" style={{ overflowWrap: 'anywhere' }}>
                {error}
              </Text>
            )}
          </>
        )
      },
    },
  ]

  return (
    <Panel
      flush
      title="Tables"
      hint={isReady && `${lines.length} in all · ${numberOf('onlyLeft')} only left · ${numberOf('onlyRight')} only right · ${numberOf('differs')} differ · ${numberOf('same')} the same${numberOf('sameCount') ? ` · ${numberOf('sameCount')} with the same number of rows` : ''}`}
      actions={
        <>
          <Switch label="Only differences" checked={onlyDifferences} onChange={(event) => setOnlyDifferences(event.currentTarget.checked)} />
          {progress ? (
            <Button
              size="compact-xs"
              variant="default"
              onClick={() => {
                abort.current?.abort()
                setProgress(undefined)
              }}
            >
              Stop ({progress.done} of {progress.all})
            </Button>
          ) : (
            <>
              <Button
                size="compact-xs"
                variant="default"
                loading={objects.left.isFetching || objects.right.isFetching}
                onClick={() => {
                  setAnswers({})
                  void client.invalidateQueries({ queryKey: ['mysql', 'viewer'] })
                }}
              >
                Refresh
              </Button>
              <Button size="compact-xs" variant="light" disabled={!isReady} onClick={() => ask('count', lines)}>
                Count rows
              </Button>
              <Button size="compact-xs" disabled={!isReady} title="Reads every row of every table on both sides" onClick={() => ask('checksum', lines)}>
                Compare content
              </Button>
            </>
          )}
        </>
      }
    >
      <ErrorNote error={objects.left.error ?? objects.right.error} />
      {left.target === right.target && left.database === right.database && (
        <Text c="orange" fz="sm" p="sm">
          Both sides are the same database.
        </Text>
      )}
      <DataTable
        columns={columns}
        rows={isReady ? shown : []}
        rowKey={({ name }) => name}
        empty={!isReady ? 'Loading…' : onlyDifferences ? 'No difference found so far.' : 'Both databases are empty.'}
      />
      <Text c="dimmed" fz="xs" p="sm">
        ~ is the server's estimate and may be far off. “Compare content” uses CHECKSUM TABLE: equal numbers mean equal rows. Different MySQL versions or row formats can give
        different numbers for the same rows.
      </Text>
    </Panel>
  )
}

const labels: Record<Verdict, { label?: string; color?: string }> = {
  same: { label: 'the same', color: 'teal' },
  sameCount: { label: 'same number of rows', color: 'gray' },
  differs: { label: 'differs', color: 'red' },
  onlyLeft: { label: 'only left', color: 'red' },
  onlyRight: { label: 'only right', color: 'red' },
  failed: { label: 'not known', color: 'orange' },
  unknown: {},
}
