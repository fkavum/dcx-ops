import { Button, Checkbox, Group, SegmentedControl, SimpleGrid, Stack, Text, TextInput } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { useState, type ReactNode } from 'react'
import { FolderField } from '../../../components/FolderField'
import { LinesField } from '../../../components/LinesField'
import { VariablesField } from '../../../components/VariablesField'
import { listFolder, useProjectFolder } from '../../projects/api'
import type { CommandForm, ComposeForm } from './forms'

// The fields of ComposeConfig and CommandConfig, wherever a service or project has one.

interface FieldsProps<T> {
  project: string
  value: T
  onChange: (value: T) => void
  /** For a field of this object: "files". */
  errorOf: (field: string) => string | undefined
}

export function ComposeFields({ project, value, onChange, errorOf }: FieldsProps<ComposeForm>) {
  const folder = useProjectFolder(project)
  const set = (part: Partial<ComposeForm>) => onChange({ ...value, ...part })
  const here = folder && resolve(folder.base, value.workingDirectory)
  const found = useQuery({ queryKey: ['system', 'folders', 'compose', here], queryFn: () => listFolder(here!), enabled: !!here, retry: false })
  const files = (found.data?.files ?? []).filter((name) => /compose.*\.ya?ml$/i.test(name) && !value.files.includes(name))

  return (
    <Stack gap="sm">
      <FolderField label="Folder" description="Where the compose file is. Relative to the project’s folder; empty: that folder" placeholder="docker" value={value.workingDirectory} error={errorOf('workingDirectory')} relativeTo={folder} onChange={(workingDirectory) => set({ workingDirectory })} />
      <SimpleGrid cols={2} spacing="sm">
        <div>
          <LinesField label="Compose files" description="One on each line. Empty: Docker’s usual one, docker-compose.yml or compose.yaml" placeholder="docker-compose.yml" value={value.files} error={errorOf('files')} onChange={(next) => set({ files: next })} />
          {files.length > 0 && (
            <Group gap={4} mt={4}>
              <Text fz="xs" c="dimmed">
                In that folder:
              </Text>
              {files.map((name) => (
                <Button key={name} size="compact-xs" variant="default" title="Use this file" onClick={() => set({ files: [...value.files, name] })}>
                  {name}
                </Button>
              ))}
            </Group>
          )}
        </div>
        <TextInput label="Service in the file" description="Its name under “services:”. Empty: all of them" placeholder="web" value={value.service} error={errorOf('service')} onChange={(event) => set({ service: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
      </SimpleGrid>
      <Checkbox label="Build the image first" description="docker compose up --build: for a service made from your own Dockerfile" checked={value.build} onChange={(event) => set({ build: event.currentTarget.checked })} />
      <More label="More: project name, env file, profiles, variables" opened={!!(value.projectName || value.envFile || value.profiles.length > 0 || Object.keys(value.env).length > 0)}>
        <SimpleGrid cols={2} spacing="sm">
          <TextInput label="Compose project" description="docker compose -p. Empty: the name of the folder. Give one when it is called just “docker”: projects with the same name are one for Docker" value={value.projectName} error={errorOf('projectName')} onChange={(event) => set({ projectName: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
          <TextInput label="Env file" description="docker compose --env-file" placeholder=".env.local" value={value.envFile} error={errorOf('envFile')} onChange={(event) => set({ envFile: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
        </SimpleGrid>
        <LinesField label="Profiles" description="One on each line" value={value.profiles} error={errorOf('profiles')} onChange={(profiles) => set({ profiles })} />
        <VariablesField label="Environment variables" description="For docker compose itself, as in ${NAME} in the file" value={value.env} error={errorOf('env')} onChange={(env) => set({ env })} />
      </More>
    </Stack>
  )
}

export function CommandFields({ project, value, onChange, errorOf }: FieldsProps<CommandForm>) {
  const folder = useProjectFolder(project)
  const set = (part: Partial<CommandForm>) => onChange({ ...value, ...part })
  return (
    <Stack gap="sm">
      <SegmentedControl
        size="xs"
        style={{ alignSelf: 'flex-start' }}
        value={value.isShell ? 'shell' : 'program'}
        onChange={(kind) => set({ isShell: kind === 'shell' })}
        data={[
          { value: 'program', label: 'A program' },
          { value: 'shell', label: 'A line as in a terminal' },
        ]}
      />
      {value.isShell ? (
        <TextInput label="Command line" withAsterisk description="Runs in bash, so && and variables work" placeholder="npm install && npm run dev" value={value.shell} error={errorOf('shell') ?? errorOf('program')} onChange={(event) => set({ shell: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
      ) : (
        <SimpleGrid cols={2} spacing="sm">
          <TextInput label="Program" withAsterisk description="A name on the PATH, or a path in the folder below" placeholder="npm" value={value.program} error={errorOf('program')} onChange={(event) => set({ program: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
          <LinesField label="Arguments" description="One on each line, without quotes" placeholder={'run\ndev'} value={value.args} error={errorOf('args')} onChange={(args) => set({ args })} />
        </SimpleGrid>
      )}
      <FolderField label="Folder" description="Where it runs. Relative to the project’s folder; empty: that folder" placeholder="client" value={value.workingDirectory} error={errorOf('workingDirectory')} relativeTo={folder} onChange={(workingDirectory) => set({ workingDirectory })} />
      <More label="More: environment variables" opened={Object.keys(value.env).length > 0}>
        <VariablesField label="Environment variables" value={value.env} error={errorOf('env')} onChange={(env) => set({ env })} />
      </More>
    </Stack>
  )
}

/** What most people never need, one click away. Open from the start when something is set in it. */
export function More({ label, opened, children }: { label: string; opened: boolean; children: ReactNode }) {
  const [open, setOpen] = useState(opened)
  return (
    <div>
      <Button size="compact-xs" variant="subtle" color="gray" aria-expanded={open} onClick={() => setOpen(!open)}>
        {open ? '▾' : '▸'} {label}
      </Button>
      {open && (
        <Stack gap="sm" pt="xs">
          {children}
        </Stack>
      )}
    </div>
  )
}

const resolve = (base: string, path: string) => (/^([/~]|[A-Za-z]:)/.test(path.trim()) ? path.trim() : `${base}/${path.trim()}`)
