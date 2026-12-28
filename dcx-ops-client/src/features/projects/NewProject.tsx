import { Anchor, Button, Group, Stack, Stepper, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { ApiError } from '../../api/client'
import { useCheckedRequest } from '../../api/projectForm'
import { fieldError } from '../../api/projects'
import type { AppConfig } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { FolderField } from '../../components/FolderField'
import { Page } from '../../components/Page'
import { Panel } from '../../components/Panel'
import { useUnsavedChanges } from '../../components/useUnsavedChanges'
import { useSetProjectsRoot } from '../settings/api'
import { createProject, toId, useCatalogChanges } from './api'
import { DefinitionFields, ProjectFolderField, type Location } from './ProjectFields'
import { ProjectRepos } from './ProjectRepos'

/** Name, folder, repositories, and on to the first service. The project is made after the second step; what follows changes it. */
export function NewProject({ config }: { config: AppConfig }) {
  const navigate = useNavigate()
  const { create } = useCatalogChanges()
  const [step, setStep] = useState(0)
  const [created, setCreated] = useState<string>()
  const [values, setValues] = useState({ name: '', id: '', description: '', folder: '', location: 'config' as Location, file: '' })
  /** What follows the name until it is typed itself. */
  const [own, setOwn] = useState<string[]>([])
  const { question } = useUnsavedChanges(!created && values.name.trim() !== '')

  const change = (part: Partial<typeof values>, typed = Object.keys(part)) => {
    create.reset()
    const nowOwn = [...own, ...typed]
    setOwn(nowOwn)
    setValues((current) => {
      const next = { ...current, ...part }
      if (!nowOwn.includes('id')) next.id = toId(next.name)
      if (!nowOwn.includes('folder')) next.folder = next.id
      if (!nowOwn.includes('file')) next.file = next.folder
      return next
    })
  }

  const request = { id: values.id.trim(), name: values.name, description: values.description, rootPath: values.folder, file: values.location === 'repository' ? values.file : null }
  // The first step looks at the name only: where the file goes is not asked yet.
  const asked = step === 0 ? { ...request, file: null } : request
  const check = useCheckedRequest(!created && values.name.trim() ? asked : undefined, (sent) => createProject(sent, true))
  const error = create.error ?? check.error
  const isTaken = error instanceof ApiError && error.status === 409 && !!fieldError(error, 'file')
  const idError = fieldError(error, 'id')
  const project = config.projects.find(({ id }) => id === created)

  const make = (useExisting = false) =>
    create.mutate(
      { ...request, useExisting },
      {
        onSuccess: ({ project: made }) => {
          setCreated(made!.id)
          setStep(2)
        },
      },
    )

  if (!config.projectsRoot) {
    return (
      <Page title="Add a project">
        <RootFirst />
      </Page>
    )
  }

  return (
    <Page title="Add a project">
      <div style={{ maxWidth: 760 }}>
        <Stepper size="xs" active={step} mb="md">
          <Stepper.Step label="Name" />
          <Stepper.Step label="Folder" />
          <Stepper.Step label="Repositories" description="optional" />
          <Stepper.Step label="First service" />
        </Stepper>

        {step === 0 && (
          <form
            onSubmit={(event) => {
              event.preventDefault()
              if (check.isGood) setStep(1)
            }}
          >
            <Panel title="What is it called?">
              <Stack gap="sm">
                <TextInput data-autofocus autoFocus label="Name" withAsterisk description="The title of its tab" placeholder="My Shop" value={values.name} onChange={(event) => change({ name: event.currentTarget.value })} autoComplete="off" />
                <TextInput
                  label="Id"
                  withAsterisk
                  description="Used in web addresses and file names: lowercase letters, digits and dashes. Made from the name"
                  placeholder="my-shop"
                  value={values.id}
                  error={values.name.trim() ? idError : undefined}
                  onChange={(event) => change({ id: event.currentTarget.value })}
                  autoComplete="off"
                  spellCheck={false}
                />
                <TextInput label="Description" value={values.description} onChange={(event) => change({ description: event.currentTarget.value })} autoComplete="off" />
                {!idError && <ErrorNote error={values.name.trim() ? error : undefined} />}
                <Group justify="flex-end" gap="xs">
                  <Button component={Link} to="/general/projects" variant="default">
                    Cancel
                  </Button>
                  <Button type="submit" disabled={!check.isGood}>
                    Next
                  </Button>
                </Group>
              </Stack>
            </Panel>
          </form>
        )}

        {step === 1 && (
          <form
            onSubmit={(event) => {
              event.preventDefault()
              if (check.isGood) make()
            }}
          >
            <Panel title="Where is it?">
              <Stack gap="md">
                <ProjectFolderField value={values.folder} error={fieldError(error, 'rootPath')} onChange={(folder) => change({ folder })} />
                <DefinitionFields location={values.location} file={values.file} error={isTaken ? undefined : fieldError(error, 'file')} onChange={(part) => change(part)} />
                {isTaken ? (
                  <Group gap="xs">
                    <Text fz="sm" c="orange">
                      A definition of a project is there already.
                    </Text>
                    <Button variant="default" loading={create.isPending} onClick={() => make(true)}>
                      Use the one that is there
                    </Button>
                  </Group>
                ) : (
                  !(error instanceof ApiError && error.fields.length > 0) && <ErrorNote error={error} />
                )}
                <Group justify="flex-end" gap="xs">
                  <Button variant="default" onClick={() => setStep(0)}>
                    Back
                  </Button>
                  <Button type="submit" disabled={!check.isGood} loading={create.isPending}>
                    Create the project
                  </Button>
                </Group>
              </Stack>
            </Panel>
          </form>
        )}

        {step === 2 && project && (
          <Stack gap="sm">
            <ProjectRepos config={config} project={project} />
            <Text c="dimmed" fz="xs">
              Optional. With its git repositories listed, one button clones the project on another PC. This can also be done later, in the project’s settings.
            </Text>
            <Group justify="flex-end">
              <Button onClick={() => setStep(3)}>{project.repos.length > 0 ? 'Next' : 'Skip'}</Button>
            </Group>
          </Stack>
        )}

        {step === 3 && project && (
          <Panel title={`${project.name} is there`}>
            <Stack gap="sm">
              <Text fz="sm">
                Now say what runs in it. A service is one part that can be started, for example a web server, a client or a database: with docker compose, or with any command.
              </Text>
              <Group gap="xs">
                <Button onClick={() => navigate(`/projects/${project.id}/services/edit/new`)}>Add the first service</Button>
                <Button variant="default" onClick={() => navigate(`/projects/${project.id}/environments`)}>
                  Add its servers first
                </Button>
                <Anchor component={Link} to={`/projects/${project.id}/services`} fz="sm">
                  Later
                </Anchor>
              </Group>
            </Stack>
          </Panel>
        )}
      </div>
      {question}
    </Page>
  )
}

/** Without it no path of a project means anything. */
export function RootFirst() {
  const save = useSetProjectsRoot()
  const [root, setRoot] = useState('')
  return (
    <div style={{ maxWidth: 760 }}>
      <Panel title="First: where are your projects?">
        <form
          onSubmit={(event) => {
            event.preventDefault()
            save.mutate(root)
          }}
        >
          <Stack gap="sm">
            <FolderField
              label="Projects root"
              description="The folder on this PC that holds all your projects. Every other path is relative to it, so on another PC this is the only one to change"
              value={root}
              onChange={(path) => {
                setRoot(path)
                save.reset()
              }}
            />
            <ErrorNote error={save.error} />
            <Group justify="flex-end">
              <Button type="submit" disabled={!root.trim()} loading={save.isPending}>
                Save and go on
              </Button>
            </Group>
          </Stack>
        </form>
      </Panel>
    </div>
  )
}
