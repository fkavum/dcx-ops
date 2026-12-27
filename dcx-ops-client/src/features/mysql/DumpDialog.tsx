import { Button, Checkbox, Group, Loader, Modal, MultiSelect, Select, Stack, Text } from '@mantine/core'
import { useState } from 'react'
import type { JobInfo } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { formatBytes } from '../../components/format'
import { useDatabases, useStartJob, useTables, type DumpRequest, type S3Status, type TargetInfo } from './api'
import { useTargetStates } from './state'
import { TargetNotice } from './TargetState'

interface DumpDialogProps {
  target: TargetInfo
  bucket: S3Status | undefined
  /** URL of the Databases page. */
  base: string
  onStarted: (job: JobInfo) => void
  onClose: () => void
}

/** Mounted per opening. */
export function DumpDialog({ target, bucket, base, onStarted, onClose }: DumpDialogProps) {
  const [database, setDatabase] = useState(target.database)
  const [tables, setTables] = useState<string[]>([])
  const [schemaOnly, setSchemaOnly] = useState(false)
  const [upload, setUpload] = useState(false)
  const server = useDatabases(target.name)
  const entry = useTargetStates()(target.name)
  const info = server.data?.databases.find(({ name }) => name === database)
  const tableList = useTables(target.name, info ? database : null)
  const start = useStartJob<DumpRequest>('dump', onStarted)

  return (
    <Modal opened onClose={onClose} title={`Dump from ${target.name}`} centered>
      <form
        onSubmit={(event) => {
          event.preventDefault()
          if (info) start.mutate({ target: target.name, database, tables, schemaOnly, upload })
        }}
      >
        <Stack gap="sm">
          <Text c="dimmed" fz="xs">
            {target.where}
            {server.data && ` · MySQL ${server.data.version}`}
          </Text>
          {server.error ? <TargetNotice entry={entry} base={base} error={server.error} onTry={() => void server.refetch()} /> : <ErrorNote error={tableList.error} />}
          <Select
            label="Database"
            data={[...new Set([database, ...(server.data?.databases ?? []).map(({ name }) => name)])]}
            value={database}
            allowDeselect={false}
            onChange={(value) => {
              setDatabase(value ?? database)
              setTables([])
            }}
            error={server.data && !info ? 'Not on this server' : undefined}
            description={info && `${info.tables} tables and views, about ${formatBytes(info.bytes)}`}
            rightSection={server.isLoading ? <Loader size={14} /> : undefined}
          />
          <MultiSelect
            label="Tables"
            placeholder={tables.length ? undefined : 'All, with routines and events'}
            description={tables.length > 0 ? 'Only these tables; routines and events are left out' : undefined}
            searchable
            clearable
            data={(tableList.data ?? []).map(({ name, bytes, isView }) => ({ value: name, label: isView ? `${name} (view)` : `${name} (${formatBytes(bytes)})` }))}
            value={tables}
            onChange={setTables}
          />
          <Checkbox label="Structure only, no rows" checked={schemaOnly} onChange={(event) => setSchemaOnly(event.currentTarget.checked)} />
          <Checkbox
            label="Upload to S3 afterwards"
            description={bucket && !bucket.configured ? bucket.problem : undefined}
            disabled={!bucket?.configured}
            checked={upload}
            onChange={(event) => setUpload(event.currentTarget.checked)}
          />
          <ErrorNote error={start.error} />
          <Group justify="flex-end" gap="xs">
            <Button variant="default" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" disabled={!info} loading={start.isPending}>
              Dump
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}
