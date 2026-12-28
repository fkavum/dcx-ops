import { Anchor, Button, Code, Group, Stack, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { ApiError } from '../../api/client'
import { useConfig } from '../../api/hooks'
import { useCheckedRequest, useProjectForm } from '../../api/projectForm'
import { fieldError, useProjects } from '../../api/projects'
import type { ProjectConfig, ProjectFile } from '../../api/types'
import type { ProjectSectionProps } from '../../app/sections'
import { ErrorNote } from '../../components/ErrorNote'
import { MoveButtons } from '../../components/MoveButtons'
import { Page } from '../../components/Page'
import { Panel } from '../../components/Panel'
import { SaveBar } from '../../components/SaveBar'
import { useUnsavedChanges } from '../../components/useUnsavedChanges'
import { renameOpenLogs } from '../logs/selection'
import { moveProject, useCatalogChanges, type MoveRequest } from './api'
import { DefinitionFields, ProjectFolderField } from './ProjectFields'
import { ProjectRepos } from './ProjectRepos'
import { RemoveProjectDialog } from './RemoveProjectDialog'

export default function ProjectSettingsPage({ config, project }: ProjectSectionProps) {
  const [removing, setRemoving] = useState(false)
  const [saved, setSaved] = useState(false)
  const file = useConfig().data?.projectFiles.find(({ id }) => id === project.id)
  const projects = useProjects().data ?? []
  const { sort } = useCatalogChanges()

  return (
    <Page title="Settings">
      {/* A new form when the stored values change, by saving or by hand. */}
      <BasicForm key={JSON.stringify([project.name, project.description, project.rootPath])} project={project} saved={saved} onSaved={() => setSaved(true)} />
      <Panel
        title="Position"
        hint="Among the tabs"
        actions={<MoveButtons keys={projects.map(({ id }) => id)} item={project.id} disabled={sort.isPending || projects.length === 0} onSort={(order) => sort.mutate(order)} />}
      >
        <Text fz="sm">{projects.map(({ id, name }) => (id === project.id ? <b key={id}> {name} </b> : <span key={id}> {name} </span>))}</Text>
        <ErrorNote error={sort.error} />
      </Panel>
      {file && <DefinitionPanel key={`${file.path} ${file.state}`} project={project} file={file} />}
      <ProjectRepos config={config} project={project} />
      <Panel title="Remove this project" hint="Only from DCX Ops: no folders, repositories or data are deleted">
        <Button color="red" variant="light" disabled={!file} onClick={() => setRemoving(true)}>
          Remove {project.name}…
        </Button>
      </Panel>
      <Text c="dimmed" fz="xs">
        More of this project:{' '}
        {[
          ['services/edit', 'services and how they start'],
          ['environments', 'environments and endpoints'],
          ['logs/edit', 'log sources'],
          ['scripts', 'scripts'],
          ['databases', 'databases'],
        ].map(([to, label], index) => (
          <span key={to}>
            {index > 0 && ', '}
            <Anchor component={Link} to={`/projects/${project.id}/${to}`} inherit>
              {label}
            </Anchor>
          </span>
        ))}
        .
      </Text>
      {removing && file && <RemoveProjectDialog id={project.id} name={project.name} file={file} onClose={() => setRemoving(false)} />}
    </Page>
  )
}

function BasicForm({ project, saved, onSaved }: { project: ProjectConfig; saved: boolean; onSaved: () => void }) {
  const navigate = useNavigate()
  const form = useProjectForm({
    project: project.id,
    place: [],
    initial: { name: project.name, id: project.id, description: project.description ?? '', rootPath: project.rootPath },
    onSaved: () => {
      onSaved()
      if (newId === project.id) return
      renameOpenLogs({ project: project.id }, { project: newId })
      leave()
      void navigate(`/projects/${newId}/settings`, { replace: true })
    },
  })
  const { values, set, errorOf } = form
  const { question, leave } = useUnsavedChanges(form.dirty)
  const newId = values.id.trim()

  return (
    <Panel title="Project">
      <form
        onSubmit={(event) => {
          event.preventDefault()
          if (form.canSave) form.save().catch(() => {})
        }}
      >
        <Stack gap="sm" maw={760}>
          <TextInput label="Name" withAsterisk description="The title of its tab" value={values.name} error={errorOf('name')} onChange={(event) => set({ name: event.currentTarget.value })} autoComplete="off" />
          <TextInput label="Description" value={values.description} error={errorOf('description')} onChange={(event) => set({ description: event.currentTarget.value })} autoComplete="off" />
          <ProjectFolderField value={values.rootPath} error={errorOf('rootPath')} onChange={(rootPath) => set({ rootPath })} />
          <TextInput
            label="Id"
            withAsterisk
            description={newId === project.id ? 'In web addresses and file names. Seldom worth changing' : 'Stop the project first: jobs stay under the old id, also those that run now'}
            value={values.id}
            error={errorOf('id')}
            onChange={(event) => set({ id: event.currentTarget.value })}
            autoComplete="off"
            spellCheck={false}
          />
          <SaveBar problem={form.problem(['name', 'description', 'rootPath', 'id'])} canSave={form.canSave} saving={form.saving} saved={saved && !form.dirty} />
        </Stack>
      </form>
      {question}
    </Panel>
  )
}

function DefinitionPanel({ project, file }: { project: ProjectConfig; file: ProjectFile }) {
  const { move } = useCatalogChanges()
  const [moving, setMoving] = useState(false)
  const [target, setTarget] = useState({ location: file.location === 'config' ? ('repository' as const) : ('config' as const), file: file.file ?? project.rootPath })
  const request: MoveRequest = { file: target.location === 'repository' ? target.file : null }
  const isSame = target.location === file.location && (target.location === 'config' || target.file === file.file)
  const check = useCheckedRequest(moving && !isSame ? request : undefined, (sent) => moveProject(project.id, sent, true))
  const error = move.error ?? check.error
  const isTaken = error instanceof ApiError && error.status === 409 && !!fieldError(error, 'file')
  const go = (useExisting: boolean) => move.mutate({ id: project.id, request: { ...request, useExisting } })

  return (
    <Panel
      title="Definition file"
      hint={file.location === 'config' ? 'in the app’s config folder: only on this PC' : 'in a repository: travels with the project'}
      actions={
        !moving && (
          <Button variant="default" onClick={() => setMoving(true)}>
            Move…
          </Button>
        )
      }
    >
      <Stack gap="sm" maw={760}>
        <Text fz="sm">
          Everything on these pages is in <Code>{file.path}</Code>
          {file.state === 'copy' && <> , because {file.file} is not on this PC yet. As soon as it is there, that one counts</>}. It can be edited by hand too; the app picks that up.
        </Text>
        {moving && (
          <>
            <DefinitionFields
              location={target.location}
              file={target.file}
              error={isTaken ? undefined : fieldError(error, 'file')}
              onChange={(part) => {
                move.reset()
                setTarget((current) => ({ ...current, ...part }) as typeof target)
              }}
            />
            {isTaken && (
              <Group gap="xs">
                <Text fz="sm" c="orange">
                  A definition is there already. Using it replaces what is set here; ours goes to the backups.
                </Text>
                <Button variant="default" loading={move.isPending} onClick={() => go(true)}>
                  Use the one that is there
                </Button>
              </Group>
            )}
            {!fieldError(error, 'file') && <ErrorNote error={error} />}
            <Group gap="xs" justify="flex-end">
              <Button variant="default" onClick={() => setMoving(false)}>
                Cancel
              </Button>
              <Button disabled={!check.isGood} loading={move.isPending} onClick={() => go(false)}>
                Move it
              </Button>
            </Group>
          </>
        )}
      </Stack>
    </Panel>
  )
}
