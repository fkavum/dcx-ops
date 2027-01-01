import { Alert, Autocomplete, Button, Checkbox, Group, Modal, MultiSelect, Select, SimpleGrid, Stack, Text, TextInput } from '@mantine/core'
import { useMutation } from '@tanstack/react-query'
import { useState, type ChangeEvent } from 'react'
import type { AppConfig, MysqlTargetConfig } from '../../api/types'
import { findEnvironment } from '../../components/environments'
import { ErrorNote } from '../../components/ErrorNote'
import { ContainerField } from '../logs/edit/ContainerField'
import { nameWithLabelOf } from '../ssh/names'
import { serverNameOf, testTarget, useBucket, useTargetChanges, useTargets, type TargetForm } from './api'
import { useBackups } from './backups/api'
import { BackupDialog } from './backups/BackupDialog'

export type TargetStart = Partial<Pick<TargetForm, 'projects' | 'environment' | 'host'>>

interface TargetDialogProps {
  config: AppConfig
  /** Missing: a new one. */
  target?: MysqlTargetConfig
  /** What a new one begins with. */
  start?: TargetStart
  onClose: () => void
}

/** "shop-dev" for the database of shop on dev, when that is not in use. */
function usualName(config: AppConfig, start?: TargetStart) {
  const name = start?.projects?.length === 1 && start.environment ? `${start.projects[0]}-${start.environment}` : ''
  return config.mysqlTargets.some((target) => target.name === name) ? '' : name
}

/** Mounted per opening. */
export function TargetDialog({ config, target, start, onClose }: TargetDialogProps) {
  const { save } = useTargetChanges()
  const test = useMutation({ mutationFn: testTarget })
  const isProduction = (name: string, projects: string[]) => findEnvironment(config, name, projects)?.kind === 'production'
  const [scheduling, setScheduling] = useState(false)
  const info = useTargets().data?.find(({ name }) => name === target?.name)
  const bucket = useBucket().data
  const backups = useBackups().data?.targets.find((item) => item.target === target?.name)
  const [port, setPort] = useState(String(target?.port ?? 3306))
  const [form, setForm] = useState({
    name: target?.name ?? usualName(config, start),
    projects: target ? config.projects.filter(({ databases }) => databases.includes(target.name)).map(({ id }) => id) : (start?.projects ?? []),
    environment: target?.environment ?? start?.environment ?? '',
    server: target?.server ?? '',
    mode: target?.mode ?? ('container' as const),
    host: target?.host ?? start?.host ?? '',
    container: target?.container ?? '',
    address: target?.address || '127.0.0.1',
    database: target?.database ?? '',
    user: target?.user ?? 'root',
    password: '',
    protected: target?.protected ?? isProduction(start?.environment ?? '', start?.projects ?? []),
  })
  const change = (part: Partial<typeof form>) => {
    setForm((current) => ({ ...current, ...part }))
    test.reset()
    save.reset()
  }
  const text = (field: 'name' | 'server' | 'container' | 'address' | 'database' | 'user' | 'password') => ({
    value: form[field],
    onChange: (event: ChangeEvent<HTMLInputElement>) => change({ [field]: event.currentTarget.value }),
    autoComplete: field === 'password' ? 'new-password' : 'off',
    spellCheck: false,
  })
  // The backend never sends a password; an untouched field goes back as null, which keeps the stored one.
  const toSend = (): TargetForm => ({ ...form, port: Number(port) || 0, password: form.password || null })
  // One that is gone still shows, so that saving does not change it unnoticed.
  const hosts = [...new Set([...config.hosts.filter(({ kind }) => kind === 'remote').map(({ name }) => name), ...(form.host ? [form.host] : [])])]
  // Of the chosen projects; without one, of all.
  const environments = (form.projects.length > 0 ? config.projects.filter(({ id }) => form.projects.includes(id)) : config.projects).flatMap((project) => project.environments)
  const implied = form.host ? (environments.find(({ host }) => host === form.host)?.name ?? form.host) : 'local'
  const group = form.environment || implied

  return (
    <Modal opened onClose={onClose} closeOnEscape={!scheduling} title={target ? `Edit ${target.name}` : 'Add a database target'} size="lg" centered>
      <form
        onSubmit={(event) => {
          event.preventDefault()
          save.mutate({ original: target?.name, form: toSend() }, { onSuccess: onClose })
        }}
      >
        <Stack gap="sm">
          <SimpleGrid cols={2} spacing="sm">
            <TextInput data-autofocus label="Name" withAsterisk placeholder="shop-dev" description={target ? 'Its projects follow a new name' : 'Unique, e.g. app and environment'} {...text('name')} />
            <MultiSelect
              label="Projects"
              description="Whose Databases page shows it"
              data={config.projects.map(({ id, name }) => ({ value: id, label: name }))}
              value={form.projects}
              onChange={(projects) => change({ projects })}
            />
            <Select
              label="Host"
              description="Where Docker or the MySQL client runs"
              allowDeselect={false}
              data={[{ value: '', label: 'This PC' }, ...hosts.map((name) => ({ value: name, label: nameWithLabelOf(config.hosts, name) }))]}
              value={form.host}
              onChange={(host) => change({ host: host ?? '' })}
            />
            <Autocomplete
              label="Environment"
              description="The group it is shown in"
              placeholder={implied}
              data={[...new Set(environments.map(({ name }) => name))]}
              value={form.environment}
              onChange={(environment) => change({ environment })}
            />
            <Select
              label="MySQL is"
              description="How to reach it on that host"
              allowDeselect={false}
              data={[
                { value: 'container', label: 'in a Docker container' },
                { value: 'direct', label: 'at an address' },
              ]}
              value={form.mode}
              onChange={(mode) => change({ mode: mode === 'direct' ? 'direct' : 'container' })}
            />
            {form.mode === 'container' ? (
              <ContainerField label="Container" withAsterisk description="Its name in docker ps" host={form.host || null} value={form.container} onChange={(container) => change({ container })} />
            ) : (
              <Group gap="xs" wrap="nowrap" align="flex-start">
                <TextInput flex={1} label="Address" withAsterisk description="As seen from the host" {...text('address')} />
                <TextInput w={80} label="Port" description="Usually 3306" inputMode="numeric" value={port} onChange={(event) => setPort(event.currentTarget.value)} autoComplete="off" />
              </Group>
            )}
            <TextInput label="Database" withAsterisk description="The default; every dialog offers the others too" {...text('database')} />
            <TextInput label="User" withAsterisk description="Restoring needs one that may do everything" {...text('user')} />
            <TextInput label="Server name" description="Its dumps go to mysql/<server>/<database>/" placeholder={serverNameOf(form)} {...text('server')} />
            <TextInput label="Password" type="password" placeholder={target?.password ? 'stored; type to replace it' : 'not set'} {...text('password')} />
          </SimpleGrid>
          <Checkbox
            label="Protected"
            description="Nothing can be restored into this target. Dumps and browsing work"
            checked={form.protected}
            onChange={(event) => change({ protected: event.currentTarget.checked })}
          />
          {isProduction(group, form.projects) && !form.protected && (
            <Text c="orange" fz="sm">
              This is a {group} database, and without the lock a dump can be restored over it.
            </Text>
          )}
          <Group gap="xs">
            <Text fz="sm">Scheduled backups:</Text>
            <Text fz="sm" c="dimmed" flex={1}>
              {!target ? 'can be set up once the target is saved' : !backups?.backup ? 'none' : `${backups.scheduleText}${backups.backup.enabled ? '' : ' (off)'}`}
            </Text>
            {target && info && (
              <Button size="compact-xs" variant="default" onClick={() => setScheduling(true)}>
                {backups?.backup ? 'Change…' : 'Set up…'}
              </Button>
            )}
          </Group>
          <ErrorNote error={save.error ?? test.error} />
          {test.data && (
            <Alert color={test.data.every(({ ok }) => ok) ? 'teal' : 'red'} py="xs" role="status">
              {test.data.map((check) => (
                <Text key={check.name} fz="sm" style={{ overflowWrap: 'anywhere' }}>
                  <Text span inherit fw={600} c={check.ok ? 'teal' : 'red'}>
                    {check.ok ? '✓' : '✗'} {check.name}
                  </Text>
                  : {check.message}
                </Text>
              ))}
            </Alert>
          )}
          <Group gap="xs">
            <Button variant="default" loading={test.isPending} onClick={() => test.mutate({ original: target?.name, form: toSend() })}>
              Test
            </Button>
            <Text c="dimmed" fz="xs" flex={1}>
              With the values above, saved or not. Reads only.
            </Text>
            <Button variant="default" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" loading={save.isPending}>
              Save
            </Button>
          </Group>
        </Stack>
      </form>
      {/* Outside of the form: it has one of its own. */}
      {scheduling && target && info && <BackupDialog target={target} info={info} bucket={bucket} onClose={() => setScheduling(false)} />}
    </Modal>
  )
}
