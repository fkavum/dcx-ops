import { Button, Group, NavLink, Paper, ScrollArea, Stack, Text, TextInput } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { api, type ApiError } from '../api/client'
import { ErrorNote } from './ErrorNote'

interface FolderListing {
  path: string
  parent: string | null
  folders: string[]
  files: string[]
}

interface FolderFieldProps {
  label: string
  description?: string
  placeholder?: string
  value: string
  onChange: (path: string) => void
  error?: string
  /** Absolute folders. What is picked below "root" becomes relative to "base", as paths in a project are written. */
  relativeTo?: { base: string; root: string }
  /** Lists files too, and one of them is what is wanted. */
  files?: boolean
}

const list = (path: string, files: boolean) => api.get<FolderListing>(`/system/folders?path=${encodeURIComponent(path)}&files=${files}`)

/** Path of a folder on this PC: typed, pasted, or picked. The list comes from the backend, because a browser hides real paths. */
export function FolderField({ label, description, placeholder = '~/projects', value, onChange, error, relativeTo, files: wantsFile = false }: FolderFieldProps) {
  const [browsing, setBrowsing] = useState<string>()
  const listing = useQuery({
    queryKey: ['system', 'folders', browsing, wantsFile],
    // What is typed may not be there yet; then the list begins at the projects folder.
    queryFn: () => list(browsing!, wantsFile).catch((error: ApiError) => (relativeTo && error.status === 404 ? list(relativeTo.root, wantsFile) : Promise.reject(error))),
    enabled: browsing !== undefined,
    retry: false,
  })

  function open(path: string) {
    setBrowsing(path)
    if (!wantsFile) onChange(toWritten(path, relativeTo))
  }

  const { path = '', parent, folders = [], files = [] } = listing.data ?? {}
  const separator = path.includes('\\') ? '\\' : '/'
  const inside = (name: string) => (path.endsWith(separator) ? path + name : path + separator + name)

  return (
    <Stack gap={6}>
      <Group gap="xs" align="flex-end" wrap="nowrap">
        <TextInput
          flex={1}
          label={label}
          description={description}
          placeholder={placeholder}
          value={value}
          onChange={(event) => onChange(event.currentTarget.value)}
          error={!!error}
          autoComplete="off"
          spellCheck={false}
        />
        <Button variant="default" onClick={() => setBrowsing(browsing === undefined ? toFolder(value, relativeTo, wantsFile) : undefined)}>
          {browsing === undefined ? 'Browse…' : 'Close list'}
        </Button>
      </Group>
      {/* Below the line, so that the button stays next to the field. */}
      {error && (
        <Text c="var(--mantine-color-error)" fz={10} role="alert">
          {error}
        </Text>
      )}
      {browsing !== undefined && (
        <Paper withBorder p={6}>
          {listing.error ? (
            <Stack gap="xs">
              <ErrorNote error={listing.error} />
              <Button variant="default" onClick={() => open(relativeTo?.root ?? '~')}>
                {relativeTo ? 'Go to the projects folder' : 'Go to the home folder'}
              </Button>
            </Stack>
          ) : (
            <>
              <Group gap="xs" wrap="nowrap">
                <Button size="compact-xs" variant="default" disabled={!parent} onClick={() => parent && open(parent)}>
                  Up
                </Button>
                <Text fz="xs" ff="monospace" truncate>
                  {path}
                </Text>
              </Group>
              <ScrollArea.Autosize mah={180} mt={4}>
                {folders.map((name) => (
                  <NavLink
                    key={name}
                    component="button"
                    type="button"
                    py={3}
                    label={name}
                    onClick={() => open(inside(name))}
                  />
                ))}
                {files.map((name) => (
                  <NavLink
                    key={`file ${name}`}
                    component="button"
                    type="button"
                    py={3}
                    c="teal"
                    label={name}
                    onClick={() => {
                      onChange(toWritten(inside(name), relativeTo))
                      setBrowsing(undefined)
                    }}
                  />
                ))}
                {listing.data && folders.length + files.length === 0 && (
                  <Text c="dimmed" fz="xs" p={4}>
                    {wantsFile ? 'Nothing in it.' : 'No folders in it.'}
                  </Text>
                )}
              </ScrollArea.Autosize>
            </>
          )}
        </Paper>
      )}
    </Stack>
  )
}

const isAbsolute = (path: string) => /^([/\\~]|[A-Za-z]:)/.test(path)

/** The folder to list for what is in the field: of a file its folder, of a path with * or a date the part before that. */
function toFolder(value: string, relativeTo: FolderFieldProps['relativeTo'], isFile: boolean) {
  const parts = value.trim().split('/')
  const special = parts.findIndex((part) => /[*?%]/.test(part))
  const folder = (special >= 0 ? parts.slice(0, special) : isFile ? parts.slice(0, -1) : parts).join('/')
  return !relativeTo || isAbsolute(value.trim()) ? folder || (relativeTo ? '/' : '') : `${relativeTo.base}/${folder}`
}

/** As it is written in a project: relative when it is below the projects root, with "../" when it is next to the project's own folder. */
function toWritten(path: string, relativeTo: FolderFieldProps['relativeTo']) {
  if (!relativeTo) return path
  const split = (text: string) => text.replaceAll('\\', '/').split('/').filter(Boolean)
  const [to, from, root] = [split(path), split(relativeTo.base), split(relativeTo.root)]
  if (!root.every((part, i) => part === to[i])) return path
  let same = 0
  while (same < from.length && same < to.length && from[same] === to[same]) same++
  return [...from.slice(same).map(() => '..'), ...to.slice(same)].join('/') || '.'
}
