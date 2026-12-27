import { Button, Group, Modal, Stack, Text, TextInput } from '@mantine/core'
import { useState, type ReactNode } from 'react'
import { ErrorNote } from './ErrorNote'

interface ConfirmDialogProps {
  opened: boolean
  title: string
  /** What will happen, and to what. */
  children: ReactNode
  /** Names the action: "Restore", "Stop". */
  confirmLabel: string
  danger?: boolean
  /** The user must type this first, e.g. the database name. */
  requireText?: string
  /** May return a promise: the dialog shows progress, closes on success, and stays open with the message on an error. */
  onConfirm: () => unknown
  onClose: () => void
}

export function ConfirmDialog(props: ConfirmDialogProps) {
  const { opened, title, onClose } = props
  return (
    <Modal opened={opened} onClose={onClose} title={title} centered>
      {/* Mounted per opening, so nothing typed earlier is left. */}
      <DialogBody {...props} />
    </Modal>
  )
}

function DialogBody({ children, confirmLabel, danger, requireText, onConfirm, onClose }: ConfirmDialogProps) {
  const [typed, setTyped] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<Error>()
  const allowed = requireText === undefined || typed === requireText

  async function confirm() {
    setBusy(true)
    setError(undefined)
    try {
      await onConfirm()
      onClose()
    } catch (e) {
      setError(e as Error)
      setBusy(false)
    }
  }

  return (
    <form
      onSubmit={(event) => {
        event.preventDefault()
        if (allowed && !busy) void confirm()
      }}
    >
      <Stack gap="sm">
        <Text fz="sm" component="div">
          {children}
        </Text>
        {requireText !== undefined && (
          <TextInput
            data-autofocus
            label={`Type "${requireText}" to continue`}
            value={typed}
            onChange={(event) => setTyped(event.currentTarget.value)}
            autoComplete="off"
            spellCheck={false}
          />
        )}
        <ErrorNote error={error} />
        <Group justify="flex-end" gap="xs">
          <Button variant="default" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" color={danger ? 'red' : undefined} disabled={!allowed} loading={busy}>
            {confirmLabel}
          </Button>
        </Group>
      </Stack>
    </form>
  )
}
