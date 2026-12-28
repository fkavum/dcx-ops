import { Anchor, Badge, Button, Group, Menu, Select, Text, Tooltip } from '@mantine/core'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import type { JobInfo } from '../../api/types'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { DataTable, type Column } from '../../components/DataTable'
import { EnvironmentTag } from '../../components/EnvironmentTag'
import { ErrorNote } from '../../components/ErrorNote'
import { formatBytes, formatTime } from '../../components/format'
import { Panel } from '../../components/Panel'
import { stateOf } from '../status/api'
import { stateLabels } from '../status/states'
import { useBackupMarks } from './backups/api'
import { canUpload, deleteDump, useStartJob, type Dump, type TargetInfo, type useDumps } from './api'
import { isBlocked, useTargetStates } from './state'
import { browseUrl } from './viewer/links'

interface DumpsPanelProps {
  all: ReturnType<typeof useDumps>
  /** URL of the page. */
  base: string
  targets: TargetInfo[]
  /** Given: only dumps of these targets. */
  shown?: TargetInfo[]
  onRestore: (dump: Dump) => void
  onStarted: (job: JobInfo) => void
  onDeleted: () => void
}

/** Local files and bucket objects in one table. */
export function DumpsPanel({ all, base, targets, shown, onRestore, onStarted, onDeleted }: DumpsPanelProps) {
  const upload = useStartJob<{ file: string }>('bucket/upload', onStarted)
  const download = useStartJob<{ file: string }>('bucket/download', onStarted)
  const testRestore = useStartJob<{ source: 'local' | 's3'; file: string }>('backups/restore-test', onStarted)
  const [testing, setTesting] = useState<Dump>()
  const marks = useBackupMarks().data
  const scheduledFiles = new Set(marks?.scheduled)
  const placesToGo = (dump: Dump) => (marks?.next ?? []).filter(({ file }) => file === dump.file).map(({ place }) => (place === 's3' ? 'in S3' : 'on this PC'))
  const [deleting, setDeleting] = useState<{ dump: Dump; where: 'local' | 'bucket' }>()
  const [filter, setFilter] = useState<string | null>(null)

  const stateOfTarget = useTargetStates()
  const nameOf = ({ origin, details }: Dump) => origin.target ?? details?.target ?? origin.server ?? 'dumps folder'
  const groupOf = (dump: Dump) => `${nameOf(dump)} / ${dump.database}`
  const mine = all.dumps.filter((dump) => !shown || shown.some(({ name, server, environment, database }) => name === dump.origin.target || (server === dump.origin.server && environment === dump.origin.environment && database === dump.database)))
  const groups = [...new Set(mine.map(groupOf))].sort()
  const selected = filter !== null && groups.includes(filter) ? filter : null
  const rows = mine.filter((dump) => selected === null || groupOf(dump) === selected)
  const { bucket } = all

  const columns: Column<Dump>[] = [
    {
      key: 'dump',
      title: 'Dump',
      render: (dump) => (
        <>
          <Group gap={6}>
            <Text fz="sm" fw={600}>
              {dump.database}
            </Text>
            <Text fz="sm" c="dimmed">
              {nameOf(dump)}
            </Text>
            {dump.origin.environment && <EnvironmentTag name={dump.origin.environment} projects={targets.find(({ name }) => name === dump.origin.target)?.projects} />}
            {targets.some(({ name, browseProblem }) => name === dump.origin.target && !browseProblem) && (isBlocked(stateOfTarget(dump.origin.target), 'browse') ? (
              <Text c="dimmed" fz="xs" title={stateOfTarget(dump.origin.target)?.result?.message}>
                {dump.origin.target} {stateLabels[stateOf(stateOfTarget(dump.origin.target)!)]}
              </Text>
            ) : (
              <Anchor component={Link} to={browseUrl(base, dump.origin.target!, dump.database)} fz="xs" title="The database it was taken from, as it is now">
                Browse this database
              </Anchor>
            ))}
            {dump.details?.schemaOnly && <Badge color="gray" tt="none">structure only</Badge>}
            {dump.details?.partial && <Badge color="gray" tt="none">{dump.details.tables.length + dump.details.views.length} tables</Badge>}
            {dump.details?.beforeRestore && <Badge color="gray" tt="none">before a restore</Badge>}
            {dump.details?.scheduled || scheduledFiles.has(dump.file) ? <Badge tt="none">scheduled</Badge> : marks && !dump.details?.beforeRestore && <Badge color="gray" tt="none">by hand</Badge>}
            {placesToGo(dump).length > 0 && (
              <Tooltip label={`The rules of its schedule delete it after the next good backup: ${placesToGo(dump).join(' and ')}`}>
                <Badge color="orange" tt="none">removed next</Badge>
              </Tooltip>
            )}
          </Group>
          <Text c="dimmed" fz="xs" ff="monospace">
            {dump.file}
          </Text>
        </>
      ),
    },
    { key: 'taken', title: 'Taken', width: 190, render: (dump) => formatTime(dump.takenAt) },
    { key: 'size', title: 'Size', width: 90, align: 'right', render: (dump) => formatBytes(dump.size) },
    {
      key: 'local',
      title: 'This PC',
      width: 90,
      render: (dump) =>
        dump.local ? (
          <Badge tt="none">saved</Badge>
        ) : (
          <Button size="compact-xs" variant="default" disabled={download.isPending} onClick={() => download.mutate({ file: dump.file })}>
            Download
          </Button>
        ),
    },
    {
      key: 'bucket',
      title: 'S3',
      width: 90,
      render: (dump) =>
        dump.bucket ? (
          <Tooltip label="The bucket holds another file under this name" disabled={!dump.differs}>
            <Badge color={dump.differs ? 'orange' : undefined} tt="none">
              {dump.differs ? 'differs' : 'saved'}
            </Badge>
          </Tooltip>
        ) : (
          bucket?.configured &&
          !all.bucketError && (
            <Button size="compact-xs" variant="default" disabled={upload.isPending || !canUpload(dump.file)} title={canUpload(dump.file) ? undefined : 'Only dumps in mysql/<server>/<database>/ go to the bucket'} onClick={() => upload.mutate({ file: dump.file })}>
              Upload
            </Button>
          )
        ),
    },
    {
      key: 'actions',
      width: 170,
      align: 'right',
      render: (dump) => (
        <Group gap={6} justify="flex-end" wrap="nowrap">
          <Button size="compact-xs" variant="light" color="red" onClick={() => onRestore(dump)}>
            Restore…
          </Button>
          <Menu position="bottom-end">
            <Menu.Target>
              <Button size="compact-xs" variant="default" aria-label={`More for ${dump.file}`}>
                More
              </Button>
            </Menu.Target>
            <Menu.Dropdown>
              <Menu.Item onClick={() => setTesting(dump)}>Test restore…</Menu.Item>
              <Menu.Divider />
              <Menu.Item color="red" disabled={!dump.local} onClick={() => setDeleting({ dump, where: 'local' })}>
                Delete from this PC…
              </Menu.Item>
              <Menu.Item color="red" disabled={!dump.bucket} onClick={() => setDeleting({ dump, where: 'bucket' })}>
                Delete from S3…
              </Menu.Item>
            </Menu.Dropdown>
          </Menu>
        </Group>
      ),
    },
  ]

  return (
    <Panel
      flush
      title="Dumps"
      hint={
        bucket && (
          <>
            {bucket.configured ? `S3: ${bucket.bucket}/${bucket.prefix}mysql/` : `S3 is off: ${bucket.problem}`}{' '}
            <Anchor component={Link} to="/general/settings#s3" fz="xs">
              {bucket.configured ? 'Change' : 'Set it up'}
            </Anchor>
          </>
        )
      }
      actions={
        <Select
          aria-label="Show dumps of"
          placeholder="All dumps"
          clearable
          w={230}
          data={groups}
          value={selected}
          onChange={setFilter}
        />
      }
    >
      <ErrorNote error={all.localError} />
      <ErrorNote error={all.bucketError} />
      <ErrorNote error={upload.error ?? download.error} />
      <DataTable columns={columns} rows={rows} rowKey={(dump) => dump.file} empty={all.isLoading ? 'Loading…' : 'No dumps yet.'} />
      <ConfirmDialog
        opened={!!testing}
        title="Test whether it can be restored"
        confirmLabel="Start the test"
        onClose={() => setTesting(undefined)}
        onConfirm={() => testRestore.mutateAsync({ source: testing!.local ? 'local' : 's3', file: testing!.file })}
      >
        {testing?.file}
        <br />
        It is restored into a new MySQL container on this PC, which has no network and is removed afterwards. None of your databases is touched. Needs Docker; the first time, the image of that MySQL version is
        downloaded.
      </ConfirmDialog>
      <ConfirmDialog
        opened={!!deleting}
        title={deleting?.where === 'bucket' ? 'Delete from S3' : 'Delete from this PC'}
        confirmLabel="Delete"
        danger
        onClose={() => setDeleting(undefined)}
        onConfirm={async () => {
          if (!deleting) return
          await deleteDump(deleting.dump.file, deleting.where)
          onDeleted()
        }}
      >
        {deleting && (
          <>
            {deleting.dump.file}
            <br />
            {(deleting.where === 'local' ? deleting.dump.bucket : deleting.dump.local)
              ? `The copy ${deleting.where === 'local' ? 'in S3' : 'on this PC'} stays.`
              : 'This is the only copy.'}
          </>
        )}
      </ConfirmDialog>
    </Panel>
  )
}
