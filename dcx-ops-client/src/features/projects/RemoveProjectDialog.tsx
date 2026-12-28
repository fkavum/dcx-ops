import { Button, Checkbox, Code, Group, List, Modal, Stack, Text, TextInput } from '@mantine/core'
import { useMutation, useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { ApiError } from '../../api/client'
import { useRefreshConfig } from '../../api/projects'
import type { ProjectFile } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { removeProject } from './api'
import { UsedByList } from './UsedByList'

interface RemoveProjectDialogProps {
  id: string
  name: string
  file: ProjectFile
  onClose: () => void
}

/** Mount it per opening. */
export function RemoveProjectDialog({ id, name, file, onClose }: RemoveProjectDialogProps) {
  const navigate = useNavigate()
  const refresh = useRefreshConfig()
  const [typed, setTyped] = useState('')
  const [force, setForce] = useState(false)
  const [takeFile, setTakeFile] = useState(false)
  const isInRepository = file.location === 'repository' && file.state !== 'copy' && file.state !== 'missing'
  const check = useQuery({ queryKey: ['project-remove', id], queryFn: () => removeProject(id, {}, true), gcTime: 0, staleTime: 0, refetchOnWindowFocus: false })
  const remove = useMutation({
    mutationFn: () => removeProject(id, { force, keepFile: takeFile ? false : undefined }),
    onSuccess: async () => {
      // Away from the project's own pages before they are gone.
      await navigate('/general/projects', { state: { removed: name } })
      onClose()
      await refresh()
    },
  })
  const usedBy = check.error instanceof ApiError ? check.error.usedBy : []
  const failed = remove.error ?? (usedBy.length === 0 ? check.error : null)
  const allowed = typed === name && !check.isPending && !(usedBy.length > 0 && !force)

  return (
    <Modal opened onClose={onClose} title={`Remove ${name}?`} centered>
      <form
        onSubmit={(event) => {
          event.preventDefault()
          if (allowed) remove.mutate()
        }}
      >
        <Stack gap="sm">
          <Text fz="sm">It is taken out of DCX Ops, with its services, environments, log sources and scripts here.</Text>
          <List fz="sm">
            <List.Item>
              <b>Nothing else is deleted:</b> no folders, no repositories, no containers, no databases or dumps.
            </List.Item>
            <List.Item>
              {isInRepository && !takeFile ? (
                <>
                  Its definition stays in the repository, for others who use it: <Code>{file.path}</Code>. It can be adopted again.
                </>
              ) : file.state === 'missing' ? (
                <>There is no definition file to keep.</>
              ) : (
                <>
                  Its definition <Code>{file.path}</Code> goes to the folder <Code>backups</Code> next to the config, as <Code>removed-project-{id}</Code>, and stays there.
                </>
              )}
            </List.Item>
            <List.Item>What runs now goes on running.</List.Item>
          </List>
          {isInRepository && (
            <Checkbox label="Take the file out of the repository too" description="It goes to the backups. Everybody else gets that with the next commit" checked={takeFile} onChange={(event) => setTakeFile(event.currentTarget.checked)} />
          )}
          {usedBy.length > 0 && (
            <>
              <Text fz="sm" c="orange">
                Other projects need repositories that are listed here:
              </Text>
              <UsedByList project={id} usedBy={usedBy} onLeave={onClose} />
              <Checkbox label="Remove it anyway" description="Better first add these repositories to one of those projects. Otherwise “Set up” no longer finds them" checked={force} onChange={(event) => setForce(event.currentTarget.checked)} />
            </>
          )}
          <TextInput data-autofocus label={`Type "${name}" to continue`} value={typed} onChange={(event) => setTyped(event.currentTarget.value)} autoComplete="off" spellCheck={false} />
          <ErrorNote error={failed} />
          <Group justify="flex-end" gap="xs">
            <Button variant="default" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" color="red" disabled={!allowed} loading={remove.isPending}>
              Remove the project
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}
