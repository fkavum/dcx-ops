import { Alert, Autocomplete, Button, Checkbox, Group, Loader, Modal, Select, Stack, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import type { JobInfo } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { formatBytes, formatTime } from '../../components/format'
import { useDatabases, useStartJob, useTables, type Dump, type RestoreRequest, type TargetInfo } from './api'
import { isBlocked, useTargetGate, useTargetStates } from './state'
import { TargetNotice, TargetOption, TargetState } from './TargetState'

interface RestoreDialogProps {
  /** What is known already; the rest is chosen here. */
  dump?: Dump
  target?: TargetInfo
  dumps: Dump[]
  targets: TargetInfo[]
  /** Restoring usually stays within the project. */
  projectId?: string
  /** URL of the Databases page. */
  base: string
  /** Although the last check says that the target does not work. */
  tryAnyway?: boolean
  onStarted: (job: JobInfo) => void
  onClose: () => void
}

/** Mounted per opening, so nothing typed earlier is left. */
export function RestoreDialog({ dump, target, dumps, targets, projectId, base, tryAnyway, onStarted, onClose }: RestoreDialogProps) {
  const stateOfTarget = useTargetStates()
  const [file, setFile] = useState(dump?.file ?? null)
  const [targetName, setTargetName] = useState(() => (target ?? suggestTarget(dump, targets, projectId, (item) => !isBlocked(stateOfTarget(item.name), 'dump')))?.name ?? null)
  const destination = targets.find(({ name }) => name === targetName)
  const [database, setDatabase] = useState(destination?.database ?? '')
  const [typed, setTyped] = useState('')
  const [dumpFirst, setDumpFirst] = useState(true)
  const [clean, setClean] = useState(false)

  const chosen = dumps.find((item) => item.file === file)
  const gate = useTargetGate(targetName, 'dump', tryAnyway)
  const server = useDatabases(gate.isBlocked ? null : targetName)
  const existing = server.data?.databases.find(({ name }) => name === database)
  const filled = !!existing && existing.tables + existing.routines > 0
  const tables = useTables(targetName, filled ? database : null)
  const start = useStartJob<RestoreRequest>('restore', onStarted)
  const ready = !!chosen && !!destination && !!server.data && database !== '' && typed === database

  function submit() {
    if (!ready) return
    start.mutate({
      source: chosen.local ? 'local' : 's3',
      file: chosen.file,
      target: destination.name,
      database,
      confirm: typed,
      dumpFirst,
      clean: filled && clean,
    })
  }

  return (
    <Modal opened onClose={onClose} title="Restore a dump" centered size="lg">
      <form
        onSubmit={(event) => {
          event.preventDefault()
          submit()
        }}
      >
        <Stack gap="sm">
          <Select
            label="Dump"
            placeholder="Choose a dump"
            searchable
            allowDeselect={false}
            data={dumps.map((item) => ({ value: item.file, label: item.file }))}
            renderOption={({ option }) => {
              const origin = dumps.find((item) => item.file === option.value)?.origin.target
              return (
                <Group justify="space-between" wrap="nowrap" flex={1}>
                  <span style={{ overflowWrap: 'anywhere' }}>{option.label}</span>
                  {origin && (
                    <Group gap={6} wrap="nowrap" title="The target it was taken from. A restore does not need it.">
                      <Text span c="dimmed" fz="xs">
                        {origin}
                      </Text>
                      <TargetState entry={stateOfTarget(origin)} />
                    </Group>
                  )}
                </Group>
              )
            }}
            value={file}
            onChange={setFile}
            description={chosen && describeDump(chosen)}
          />
          <Group grow align="flex-start">
            <Select
              label="Into"
              placeholder="Choose where"
              allowDeselect={false}
              data={targets.map((item) => ({
                value: item.name,
                label: item.protected ? `${item.name} (locked)` : item.name,
                disabled: item.protected || !!item.problem,
              }))}
              renderOption={({ option }) => <TargetOption label={option.label} entry={stateOfTarget(option.value)} />}
              value={targetName}
              onChange={(value) => {
                setTargetName(value)
                setDatabase(targets.find(({ name }) => name === value)?.database ?? '')
                setTyped('')
                setClean(false)
              }}
              description={destination?.where}
            />
            <Autocomplete
              label="Database name"
              description="An existing one or a new name"
              data={(server.data?.databases ?? []).map(({ name }) => name)}
              value={database}
              onChange={(value) => {
                setDatabase(value)
                setTyped('')
                setClean(false)
              }}
              rightSection={server.isFetching ? <Loader size={14} /> : undefined}
            />
          </Group>
          {gate.isBlocked || server.error ? (
            <TargetNotice
              entry={gate.entry}
              base={base}
              error={gate.isBlocked ? undefined : server.error}
              onTry={() => {
                gate.tryAnyway()
                if (server.error) void server.refetch()
              }}
            />
          ) : (
            <ErrorNote error={tables.error} />
          )}

          {destination && server.data && database !== '' && (
            <Alert color={filled ? 'red' : 'teal'} py="xs">
              <Effect place={`${database} on ${destination.name}`} existing={existing} filled={filled} clean={clean} dump={chosen} tables={tables.data?.map(({ name }) => name)} />
            </Alert>
          )}
          {filled && (
            <>
              <Checkbox
                label={`Dump ${database} on ${destination?.name} first`}
                description="Saved on this PC; the restore stops if this fails"
                checked={dumpFirst}
                onChange={(event) => setDumpFirst(event.currentTarget.checked)}
              />
              <Checkbox
                label="Drop the whole database first"
                description="For an exact copy: nothing that is not in the dump is left"
                checked={clean}
                onChange={(event) => setClean(event.currentTarget.checked)}
              />
            </>
          )}
          <TextInput
            label={database ? `Type "${database}" to continue` : 'Choose a database first'}
            disabled={!database}
            value={typed}
            onChange={(event) => setTyped(event.currentTarget.value)}
            autoComplete="off"
            spellCheck={false}
          />
          <ErrorNote error={start.error} />
          <Group justify="flex-end" gap="xs">
            <Button variant="default" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" color="red" disabled={!ready} loading={start.isPending}>
              Restore
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}

interface EffectProps {
  place: string
  existing: { tables: number; routines: number; bytes: number } | undefined
  filled: boolean
  clean: boolean
  dump: Dump | undefined
  /** Of the destination. */
  tables: string[] | undefined
}

/** What will be overwritten. */
function Effect({ place, existing, filled, clean, dump, tables }: EffectProps) {
  if (!existing) return <Text fz="sm">{place} does not exist yet and will be created.</Text>
  if (!filled) return <Text fz="sm">{place} is empty.</Text>

  const content = `${existing.tables} tables and views, about ${formatBytes(existing.bytes)}`
  if (clean) {
    return (
      <Text fz="sm">
        <b>{place}</b> will be dropped with everything in it: {content}.
      </Text>
    )
  }

  const incoming = dump?.details && new Set([...dump.details.tables, ...dump.details.views].map((name) => name.toLowerCase()))
  const replaced = incoming && tables?.filter((name) => incoming.has(name.toLowerCase()))
  const kept = incoming && tables?.filter((name) => !incoming.has(name.toLowerCase()))
  return (
    <>
      <Text fz="sm">
        <b>{place}</b> has {content}.{' '}
        {replaced && kept
          ? `${replaced.length} will be replaced by the dump, ${kept.length} not in the dump will stay.`
          : 'Every table that is also in the dump will be replaced.'}
      </Text>
      {!!replaced?.length && <NameList title="Replaced" names={replaced} />}
      {!!kept?.length && <NameList title="Stay" names={kept} />}
    </>
  )
}

function NameList({ title, names }: { title: string; names: string[] }) {
  return (
    <Text fz="xs" c="dimmed" mah={60} style={{ overflow: 'auto' }}>
      {title}: {names.join(', ')}
    </Text>
  )
}

const describeDump = ({ details, database, takenAt, size, local }: Dump) =>
  [
    `${database}${details ? ` from ${details.target}` : ''}`,
    formatTime(takenAt),
    formatBytes(size),
    details?.schemaOnly && 'structure only',
    details?.partial && 'only some tables',
    !local && 'will be downloaded from S3 first',
  ]
    .filter(Boolean)
    .join(' · ')

/** Never a locked one: its own target, also when that is down (another database is no replacement), else a local one of the same project that works. */
function suggestTarget(dump: Dump | undefined, targets: TargetInfo[], projectId: string | undefined, isUsable: (target: TargetInfo) => boolean) {
  const usable = targets.filter((target) => !target.protected && !target.problem)
  const own = targets.find((target) => target.name === dump?.origin.target)
  const projects = projectId ? [projectId] : (own?.projects ?? [])
  return (
    usable.find((target) => target === own) ??
    usable.find((target) => !target.remote && isUsable(target) && target.projects.some((id) => projects.includes(id)))
  )
}
