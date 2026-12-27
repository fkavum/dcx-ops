import { Badge, Button, Checkbox, Group, Modal, Select, Stack, Text } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import type { AppConfig } from '../../api/types'
import { DataTable, type Column } from '../../components/DataTable'
import { ErrorNote } from '../../components/ErrorNote'
import { findRepos, useSaveRepos, type FoundRepo } from './api'

interface FindReposDialogProps {
  config: AppConfig
  opened: boolean
  onClose: () => void
}

/** Lists the clones under the projects root and puts the chosen ones into the config. */
export function FindReposDialog(props: FindReposDialogProps) {
  return (
    <Modal opened={props.opened} onClose={props.onClose} title="Repositories in the projects folder" size="75rem" centered>
      <Body {...props} />
    </Modal>
  )
}

const GENERAL = '(general)' // a Select has no empty value; an id cannot have brackets

function Body({ config, onClose }: FindReposDialogProps) {
  const found = useQuery({ queryKey: ['found-repos'], queryFn: findRepos, gcTime: 0, staleTime: 0, refetchOnWindowFocus: false })
  const save = useSaveRepos()
  const [changes, setChanges] = useState<Record<string, { project?: string | null; chosen?: boolean }>>({})
  const change = (folder: string, part: { project?: string | null; chosen?: boolean }) =>
    setChanges((current) => ({ ...current, [folder]: { ...current[folder], ...part } }))

  const projectOf = (repo: FoundRepo) => changes[repo.folder]?.project ?? (repo.project === '' ? GENERAL : repo.project)
  const isChosen = (repo: FoundRepo) => !repo.problem && projectOf(repo) !== null && (changes[repo.folder]?.chosen ?? true)
  const repos = found.data?.repos ?? []
  const chosen = repos.filter(isChosen)

  const columns: Column<FoundRepo>[] = [
    {
      key: 'chosen',
      width: 30,
      render: (repo) => (
        <Checkbox
          aria-label={`List ${repo.folder}`}
          checked={isChosen(repo)}
          disabled={!!repo.problem || projectOf(repo) === null}
          onChange={(event) => change(repo.folder, { chosen: event.currentTarget.checked })}
        />
      ),
    },
    {
      key: 'folder',
      title: 'Folder',
      render: (repo) => (
        <>
          <Text fz="sm">{repo.folder}</Text>
          <Text c={repo.problem ? 'orange' : 'dimmed'} fz="xs" style={{ overflowWrap: 'anywhere' }}>
            {repo.problem ?? repo.url}
          </Text>
          {repo.state === 'changed' && repo.configuredUrl !== repo.url && (
            <Text c="dimmed" fz="xs" style={{ overflowWrap: 'anywhere' }}>
              in the config: {repo.configuredUrl}
            </Text>
          )}
        </>
      ),
    },
    { key: 'branch', title: 'Branch', width: 150, render: (repo) => repo.problem ? null : `${repo.branch ?? 'default'}${repo.submodules ? ' + submodules' : ''}` },
    {
      key: 'project',
      title: 'Belongs to',
      width: 170,
      render: (repo) =>
        repo.problem ? null : (
          <Select
            aria-label={`${repo.folder} belongs to`}
            placeholder="not listed"
            data={[{ value: GENERAL, label: 'General (shared)' }, ...config.projects.map(({ id, name }) => ({ value: id, label: name }))]}
            value={projectOf(repo)}
            onChange={(project) => change(repo.folder, { project, chosen: true })}
          />
        ),
    },
    {
      key: 'state',
      title: 'Config',
      width: 100,
      render: ({ state }) =>
        state === 'unusable' ? null : (
          <Badge tt="none" color={state === 'new' ? 'blue' : state === 'changed' ? 'orange' : 'gray'}>
            {state === 'same' ? 'listed' : state}
          </Badge>
        ),
    },
  ]

  return (
    <Stack gap="sm">
      <Text fz="sm">
        Address, branch and submodules are read from the folders. A branch that the config has already stays. Repositories that are listed but
        not here stay too.
      </Text>
      <ErrorNote error={found.error ?? save.error} />
      <DataTable columns={columns} rows={repos} rowKey={(repo) => repo.folder} empty={found.isFetching ? 'Looking…' : 'No git repositories in the projects folder.'} />
      <Group justify="flex-end" gap="xs">
        <Button variant="default" onClick={onClose}>
          Cancel
        </Button>
        <Button
          disabled={chosen.length === 0 || found.isFetching}
          loading={save.isPending}
          onClick={() =>
            save.mutate(
              chosen.map((repo) => ({ folder: repo.folder, project: projectOf(repo) === GENERAL ? '' : projectOf(repo)! })),
              { onSuccess: onClose },
            )
          }
        >
          Save {chosen.length} to the config
        </Button>
      </Group>
    </Stack>
  )
}
