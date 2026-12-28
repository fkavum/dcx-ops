import { Alert, Button, Checkbox, Fieldset, Group, List, NumberInput, MultiSelect, Select, SimpleGrid, Stack, Switch, Text } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { useState } from 'react'
import type { BackupConfig, MysqlTargetConfig } from '../../../api/types'
import { ConfirmDialog } from '../../../components/ConfirmDialog'
import { ErrorNote } from '../../../components/ErrorNote'
import { formatBytes, formatSoon } from '../../../components/format'
import { FormDialog } from '../../../components/FormDialog'
import { NotifyToggle } from '../../../components/NotifyToggle'
import { ScheduleEditor } from '../../../components/ScheduleEditor'
import { useDatabases, type S3Status, type TargetInfo } from '../api'
import { useBackupChanges, useBackupPreview, type StoredDump } from './api'

interface BackupDialogProps {
  target: MysqlTargetConfig
  info: TargetInfo
  bucket: S3Status | undefined
  onClose: () => void
}

const newBackup = (upload: boolean): BackupConfig => ({
  enabled: true,
  schedule: { kind: 'daily', time: '03:30' },
  allDatabases: false,
  upload,
  keepLocal: false,
  keepLast: 14,
  includeManual: false,
  notify: { enabled: true },
  notifySuccess: false,
})

const toNumber = (value: number | string) => (value === '' ? undefined : Math.trunc(Number(value)))

/** The schedule of a target. Mounted per opening. */
export function BackupDialog({ target, info, bucket, onClose }: BackupDialogProps) {
  const { save, remove } = useBackupChanges()
  const [initial] = useState(() => target.backup ?? newBackup(bucket?.configured ?? false))
  const [form, setForm] = useState(initial)
  const [several, setSeveral] = useState(!!initial.databases?.length)
  const [removing, setRemoving] = useState(false)
  const change = (part: Partial<BackupConfig>) => {
    setForm((current) => ({ ...current, ...part }))
    save.reset()
  }
  const [settled] = useDebouncedValue(form, 300)
  const { data: preview, error: previewError, isPlaceholderData } = useBackupPreview(target.name, settled)
  // Connects to the server, so only when the list is needed.
  const server = useDatabases(several && !form.allDatabases ? target.name : null)
  const chosen = form.databases ?? []
  const noDatabase = several && !form.allDatabases && chosen.length === 0
  const hasRules = [form.keepLast, form.keepDays, form.keepWeeks, form.keepMonths].some((number) => number !== undefined)
  const keep = (field: 'keepLast' | 'keepDays' | 'keepWeeks' | 'keepMonths') => ({
    min: 1,
    allowDecimal: false,
    allowNegative: false,
    placeholder: '–',
    value: form[field] ?? '',
    onChange: (value: number | string) => change({ [field]: toNumber(value) }),
  })

  return (
    <FormDialog title={`Backups of ${target.name}`} dirty={form !== initial && !save.isSuccess} covered={removing} onClose={onClose}>
      <form
        onSubmit={(event) => {
          event.preventDefault()
          event.stopPropagation() // it may be opened from the form of the target
          if (!noDatabase) save.mutate({ target: target.name, backup: form }, { onSuccess: onClose })
        }}
      >
        <Stack gap="sm">
          <Switch
            label="Back up on a schedule"
            description="While DCX Ops is running, also with no page open. A backup that was missed meanwhile is made up for once"
            checked={form.enabled}
            onChange={(event) => change({ enabled: event.currentTarget.checked })}
          />
          <ScheduleEditor value={form.schedule} onChange={(schedule) => change({ schedule })} />
          <Group gap="xs" align="flex-end">
            <Select
              label="Databases"
              w={250}
              allowDeselect={false}
              data={[
                { value: 'own', label: `${target.database} (of this target)` },
                { value: 'several', label: 'These…' },
                { value: 'all', label: 'All on the server' },
              ]}
              value={form.allDatabases ? 'all' : several ? 'several' : 'own'}
              onChange={(value) => {
                setSeveral(value === 'several')
                change({ allDatabases: value === 'all', databases: value === 'several' ? [target.database] : undefined })
              }}
            />
            {several && !form.allDatabases && (
              <MultiSelect
                aria-label="Which databases"
                flex={1}
                searchable
                data={[...new Set([target.database, ...chosen, ...(server.data?.databases ?? []).map(({ name }) => name)])]}
                value={chosen}
                error={noDatabase ? 'Choose at least one' : undefined}
                onChange={(databases) => change({ databases })}
              />
            )}
          </Group>
          {server.error && (
            <Text fz="xs" c="orange">
              The databases of the server cannot be listed now: {server.error.message}
            </Text>
          )}
          {form.allDatabases && (
            <Text fz="xs" c="dimmed">
              Each is a file of its own, without those of MySQL itself. New ones are included.
            </Text>
          )}

          <Fieldset legend="Where" variant="filled" p="sm">
            <Stack gap="xs">
              <Checkbox
                label="Upload to S3"
                description={bucket && !bucket.configured ? `S3 cannot be used: ${bucket.problem}` : `${bucket?.bucket ?? ''}/${bucket?.prefix ?? ''}mysql/${info.server}/<database>/`}
                checked={form.upload}
                disabled={!bucket?.configured && !form.upload}
                onChange={(event) => change({ upload: event.currentTarget.checked, keepLocal: false })}
              />
              <Checkbox
                label="Keep the file on this PC"
                description={form.upload ? 'Otherwise it is deleted here once the bucket is known to have all of it' : 'Without S3 this PC is the only place'}
                checked={!form.upload || form.keepLocal}
                disabled={!form.upload}
                onChange={(event) => change({ keepLocal: event.currentTarget.checked })}
              />
            </Stack>
          </Fieldset>

          <Fieldset legend="What is kept" variant="filled" p="sm">
            <Stack gap="xs">
              <SimpleGrid cols={4} spacing="sm">
                <NumberInput label="Last backups" {...keep('keepLast')} />
                <NumberInput label="Days" {...keep('keepDays')} />
                <NumberInput label="Weeks, one each" {...keep('keepWeeks')} />
                <NumberInput label="Months, one each" {...keep('keepMonths')} />
              </SimpleGrid>
              <Checkbox
                label="Also for dumps made by hand"
                description="Of this target, complete ones. Otherwise a dump you made yourself is never removed by this, and not counted"
                checked={form.includeManual}
                disabled={!hasRules}
                onChange={(event) => change({ includeManual: event.currentTarget.checked })}
              />
              <Alert color={preview?.problem ? 'red' : (preview?.now.length ?? 0) > 0 ? 'orange' : 'gray'} py="xs" role="status" style={{ opacity: isPlaceholderData || settled !== form ? 0.6 : 1 }}>
                {previewError ? (
                  <Text fz="sm">{previewError.message}</Text>
                ) : preview?.problem ? (
                  <Text fz="sm">{preview.problem}</Text>
                ) : preview ? (
                  <Stack gap={4}>
                    <Text fz="sm">{preview.rules}</Text>
                    {hasRules && (
                      <>
                        <Removals title={`Of the ${preview.count === 1 ? '1 file' : `${preview.count} files`} there now, this would delete`} files={preview.now} />
                        <Removals title={`After the next backup${preview.nextRun ? ` (${formatSoon(preview.nextRun)})` : ''}, it would delete`} files={preview.next} />
                        <Text fz="xs" c="dimmed">
                          Only after a backup that went well, and only backups of {info.environment} that this target made. Saving deletes nothing.
                        </Text>
                      </>
                    )}
                    {preview.bucketProblem && (
                      <Text fz="xs" c="orange">
                        The bucket could not be looked at, so its files are not counted here: {preview.bucketProblem}
                      </Text>
                    )}
                  </Stack>
                ) : (
                  <Text fz="sm">Looking at the files…</Text>
                )}
              </Alert>
            </Stack>
          </Fieldset>

          <Fieldset legend="Messages" variant="filled" p="sm">
            <Stack gap="xs">
              <NotifyToggle
                label="Tell me when it does not work"
                description="When it fails, when there is no good backup for too long, and when it works again"
                value={form.notify ?? null}
                onChange={(notify) => change({ notify: notify ?? undefined })}
              />
              <Checkbox label="Also after each backup that went well" checked={form.notifySuccess} disabled={!form.notify?.enabled} onChange={(event) => change({ notifySuccess: event.currentTarget.checked })} />
              <SimpleGrid cols={2} spacing="sm">
                <NumberInput
                  label="Too long is, in hours"
                  description={preview && !preview.problem ? `Now: ${preview.overdueText}` : ' '}
                  placeholder="twice the time between two"
                  min={1}
                  allowDecimal={false}
                  allowNegative={false}
                  value={form.overdueHours ?? ''}
                  onChange={(value) => change({ overdueHours: toNumber(value) })}
                />
                <NumberInput
                  label="Host offline: tell me after"
                  description="Skipped backups in a row"
                  placeholder="3"
                  min={1}
                  allowDecimal={false}
                  allowNegative={false}
                  value={form.notifyAfterSkips ?? ''}
                  onChange={(value) => change({ notifyAfterSkips: toNumber(value) })}
                />
              </SimpleGrid>
            </Stack>
          </Fieldset>

          <ErrorNote error={save.error} />
          <Group gap="xs">
            {target.backup && (
              <Button variant="subtle" color="red" onClick={() => setRemoving(true)}>
                Remove schedule…
              </Button>
            )}
            <Group gap="xs" ml="auto">
              <Button variant="default" onClick={onClose}>
                Cancel
              </Button>
              <Button type="submit" loading={save.isPending} disabled={noDatabase}>
                Save
              </Button>
            </Group>
          </Group>
        </Stack>
      </form>
      <ConfirmDialog
        opened={removing}
        title={`Remove the backup schedule of ${target.name}`}
        confirmLabel="Remove"
        danger
        onClose={() => setRemoving(false)}
        onConfirm={async () => {
          await remove.mutateAsync(target.name)
          onClose()
        }}
      >
        No more backups are made or removed by themselves. The ones that are there stay. To pause it, switch it off instead.
      </ConfirmDialog>
    </FormDialog>
  )
}

function Removals({ title, files }: { title: string; files: StoredDump[] }) {
  const [opened, setOpened] = useState(false)
  return (
    <div>
      <Text fz="sm">
        {title}{' '}
        <Text span inherit fw={600}>
          {files.length === 1 ? '1 file' : `${files.length} files`}
        </Text>
        {files.length > 0 && (
          <Button size="compact-xs" variant="subtle" ml={4} aria-expanded={opened} onClick={() => setOpened(!opened)}>
            {opened ? 'Hide' : 'Which?'}
          </Button>
        )}
      </Text>
      {opened && (
        <List fz="xs" mah={160} style={{ overflow: 'auto' }}>
          {files.map((dump) => (
            <List.Item key={`${dump.place} ${dump.file}`} style={{ overflowWrap: 'anywhere' }}>
              {dump.file} ({dump.place === 's3' ? 'S3' : 'this PC'}, {formatBytes(dump.size)})
            </List.Item>
          ))}
        </List>
      )}
    </div>
  )
}
