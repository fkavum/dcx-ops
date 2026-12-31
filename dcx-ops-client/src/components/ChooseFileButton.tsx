import { Button, FileButton } from '@mantine/core'
import { useRef } from 'react'

/** Nothing pasted into a form is longer. A bigger file is the wrong one: it is cut, and still too long for the backend, which says so. */
const maxLength = 100_000

interface ChooseFileButtonProps {
  /** Of the field that gets the text. */
  label: string
  onText: (text: string, fileName: string) => void
}

/** Reads the text of a file into a field. */
export function ChooseFileButton({ label, onText }: ChooseFileButtonProps) {
  const reset = useRef<() => void>(null)

  async function read(file: File | null) {
    if (!file) return
    onText(await file.slice(0, maxLength).text(), file.name)
    // Otherwise choosing the same file again, after the field was cleared, would do nothing.
    reset.current?.()
  }

  return (
    <FileButton onChange={read} resetRef={reset}>
      {(props) => (
        <Button {...props} size="compact-xs" variant="default" aria-label={`Choose the file of: ${label}`}>
          Choose file…
        </Button>
      )}
    </FileButton>
  )
}
