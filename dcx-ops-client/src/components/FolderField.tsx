import { Button, Group, NavLink, Paper, ScrollArea, Stack, Text, TextInput } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { api } from '../api/client'
import { ErrorNote } from './ErrorNote'

interface FolderListing {
  path: string
  parent: string | null
  folders: string[]
}

interface FolderFieldProps {
  label: string
  description?: string
  placeholder?: string
  value: string
  onChange: (path: string) => void
}

/** Path of a folder on this PC: typed, pasted, or picked. The list comes from the backend, because a browser hides real paths. */
export function FolderField({ label, description, placeholder = '~/projects', value, onChange }: FolderFieldProps) {
  const [browsing, setBrowsing] = useState<string>()
  const listing = useQuery({
    queryKey: ['system', 'folders', browsing],
    queryFn: () => api.get<FolderListing>(`/system/folders?path=${encodeURIComponent(browsing!)}`),
    enabled: browsing !== undefined,
    retry: false,
  })

  function open(path: string) {
    setBrowsing(path)
    onChange(path)
  }

  const { path = '', parent, folders = [] } = listing.data ?? {}
  const separator = path.includes('\\') ? '\\' : '/'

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
          autoComplete="off"
          spellCheck={false}
        />
        <Button variant="default" onClick={() => setBrowsing(browsing === undefined ? value : undefined)}>
          {browsing === undefined ? 'Browse…' : 'Close list'}
        </Button>
      </Group>
      {browsing !== undefined && (
        <Paper withBorder p={6}>
          {listing.error ? (
            <Stack gap="xs">
              <ErrorNote error={listing.error} />
              <Button variant="default" onClick={() => open('~')}>
                Go to the home folder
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
                    onClick={() => open(path.endsWith(separator) ? path + name : path + separator + name)}
                  />
                ))}
                {listing.data && folders.length === 0 && (
                  <Text c="dimmed" fz="xs" p={4}>
                    No folders in it.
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
