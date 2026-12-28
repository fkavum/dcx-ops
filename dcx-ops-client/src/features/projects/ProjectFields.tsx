import { Button, Group, Radio, Stack, Text } from '@mantine/core'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorNote } from '../../components/ErrorNote'
import { FolderField } from '../../components/FolderField'
import { createFolder, listFolder, useProjectFolder } from './api'

interface ProjectFolderFieldProps {
  value: string
  error?: string
  onChange: (folder: string) => void
}

/** The folder of a project below the projects root: typed, picked, or made when it is not there yet. */
export function ProjectFolderField({ value, error, onChange }: ProjectFolderFieldProps) {
  const client = useQueryClient()
  const folder = useProjectFolder()
  const path = value.trim() && folder ? (/^[/~]|^[A-Za-z]:/.test(value.trim()) ? value.trim() : `${folder.root}/${value.trim()}`) : undefined
  const found = useQuery({ queryKey: ['system', 'folders', 'exists', path], queryFn: () => listFolder(path!), enabled: !!path, retry: false })
  const create = useMutation({ mutationFn: createFolder, onSuccess: () => client.invalidateQueries({ queryKey: ['system', 'folders'] }) })

  return (
    <Stack gap={6}>
      <FolderField
        label="Folder of the project"
        description={`Paths of its scripts, logs and services start here. Relative to the projects root${folder ? ` (${folder.root})` : ''}`}
        placeholder="my-shop"
        value={value}
        error={error}
        relativeTo={folder}
        onChange={(next) => {
          create.reset()
          onChange(next)
        }}
      />
      {path && found.isError && (
        <Group gap="xs">
          <Text fz="xs" c="orange">
            There is no folder {path} yet. Make it now, or leave it when a repository will be cloned there.
          </Text>
          <Button size="compact-xs" variant="default" loading={create.isPending} onClick={() => create.mutate(value.trim())}>
            Create the folder
          </Button>
        </Group>
      )}
      {path && found.isSuccess && (
        <Text fz="xs" c="teal">
          Found {found.data.path}
        </Text>
      )}
      <ErrorNote error={create.error} />
    </Stack>
  )
}

export type Location = 'config' | 'repository'

interface DefinitionFieldsProps {
  location: Location
  /** For "repository": a folder or file below the projects root. */
  file: string
  error?: string
  onChange: (part: { location?: Location; file?: string }) => void
}

/** Where the definition of a project is kept. */
export function DefinitionFields({ location, file, error, onChange }: DefinitionFieldsProps) {
  const folder = useProjectFolder()
  return (
    <Stack gap="xs">
      <Radio.Group size="xs" label="Where its settings are kept" value={location} onChange={(value) => onChange({ location: value as Location })}>
        <Stack gap={6} mt={6}>
          <Radio size="xs" value="config" label="In the app’s config folder" description="Only on this PC, in no git repository. Right when you are the only one who uses it here, and for trying things out." />
          <Radio
            size="xs"
            value="repository"
            label="Inside the project’s repository"
            description="A file dcx-ops.project.json next to the code. Everybody who pulls it and uses DCX Ops gets the same project, and it has a history in git."
          />
        </Stack>
      </Radio.Group>
      {location === 'repository' && (
        <FolderField
          label="Folder for the file"
          description="An existing folder below the projects root, normally the top of the repository"
          placeholder="my-shop"
          value={file}
          error={error}
          relativeTo={folder}
          onChange={(next) => onChange({ file: next })}
        />
      )}
    </Stack>
  )
}
