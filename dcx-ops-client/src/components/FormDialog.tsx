import { Modal } from '@mantine/core'
import { useState, type ReactNode } from 'react'
import { DiscardQuestion } from './DiscardQuestion'
import { useUnsavedChanges } from './useUnsavedChanges'

interface FormDialogProps {
  title: ReactNode
  dirty: boolean
  size?: string
  /** Another dialog is open above it, which Escape is meant for. */
  covered?: boolean
  onClose: () => void
  children: ReactNode
}

/** A dialog with a form in it that asks before changes are lost. Mount it per opening. */
export function FormDialog({ title, dirty, size = 'lg', covered = false, onClose, children }: FormDialogProps) {
  const [asking, setAsking] = useState(false)
  const { question } = useUnsavedChanges(dirty)
  // Later, or the Escape that asks would answer the question too.
  const close = () => (dirty ? window.setTimeout(() => setAsking(true)) : onClose())
  return (
    <Modal opened onClose={close} closeOnEscape={!asking && !covered} title={title} size={size} centered>
      {children}
      {question}
      <DiscardQuestion opened={asking} onStay={() => setAsking(false)} onDiscard={onClose} />
    </Modal>
  )
}
