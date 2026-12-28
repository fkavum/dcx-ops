import { Button, Group, Loader, Modal, Stack, Text } from '@mantine/core'
import { useEffect, type ReactNode } from 'react'
import { ApiError } from '../../api/client'
import { sendProjectChange, useProjectChange, type ConfigPlace } from '../../api/projects'
import { useMutation } from '@tanstack/react-query'
import { ErrorNote } from '../../components/ErrorNote'
import { UsedByList } from './UsedByList'

interface RemoveDialogProps {
  project: string
  place: ConfigPlace
  /** "the service web" */
  what: string
  /** What happens, and what does not. */
  children: ReactNode
  onRemoved?: () => void
  onClose: () => void
}

/** Removes an entry of a project. Asks the backend first whether anything still needs it, and then says what, instead of offering it. Mount it per opening. */
export function RemoveDialog({ project, place, what, children, onRemoved, onClose }: RemoveDialogProps) {
  const { mutate: ask, ...check } = useMutation({ mutationFn: sendProjectChange })
  const change = useProjectChange()
  const address = JSON.stringify(place)
  useEffect(() => ask({ project, place: JSON.parse(address), do: 'remove', validateOnly: true }), [ask, project, address])

  const error = change.error ?? check.error
  const usedBy = error instanceof ApiError ? error.usedBy : []
  return (
    <Modal opened onClose={onClose} title={usedBy.length > 0 ? `${capital(what)} is still in use` : `Remove ${what}?`} centered>
      <Stack gap="sm">
        {usedBy.length > 0 ? (
          <>
            <Text fz="sm">These refer to it. Change or remove them first, then remove it here:</Text>
            <UsedByList project={project} usedBy={usedBy} removing={place[0]} onLeave={onClose} />
          </>
        ) : (
          <>
            <Text fz="sm" component="div">
              {children}
            </Text>
            <ErrorNote error={error} />
          </>
        )}
        <Group justify="flex-end" gap="xs">
          {check.isPending && <Loader size="xs" />}
          <Button variant="default" data-autofocus onClick={onClose}>
            {usedBy.length > 0 ? 'Close' : 'Cancel'}
          </Button>
          {usedBy.length === 0 && (
            <Button
              color="red"
              disabled={!check.isSuccess}
              loading={change.isPending}
              onClick={() =>
                change.mutate(
                  { project, place, do: 'remove' },
                  {
                    onSuccess: () => {
                      onRemoved?.()
                      onClose()
                    },
                  },
                )
              }
            >
              Remove
            </Button>
          )}
        </Group>
      </Stack>
    </Modal>
  )
}

const capital = (text: string) => text[0].toUpperCase() + text.slice(1)
