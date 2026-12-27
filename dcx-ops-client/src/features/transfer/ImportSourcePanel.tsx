import { Button, Divider, FileButton, Group, Stack, Text, TextInput } from '@mantine/core'
import { useRef, useState, type DragEvent } from 'react'
import { ErrorNote } from '../../components/ErrorNote'
import { Panel } from '../../components/Panel'
import { JsonBox } from './JsonBox'
import './transfer.css'

/** ImportService.MaxLength. Checked here too, because the server hangs up on a request that is far too long, without an answer. */
const MAX_LENGTH = 20 * 1024 * 1024

/** `label` tells the user what was opened. */
export type ImportSource = { label: string; path: string } | { label: string; content: string }

interface ImportSourcePanelProps {
  isOpening: boolean
  error: Error | null
  onOpen: (source: ImportSource) => void
}

/** The three ways to hand over an export. They all go on in the same way. */
export function ImportSourcePanel({ isOpening, error, onOpen }: ImportSourcePanelProps) {
  const [path, setPath] = useState('')
  const [isOver, setIsOver] = useState(false)
  // The text stays in the box itself: it can be large, and React would copy it on every key.
  const box = useRef<HTMLTextAreaElement>(null)
  const [hasText, setHasText] = useState(false)
  const [used, setUsed] = useState<'file' | 'text' | 'path'>()

  const [tooLarge, setTooLarge] = useState(false)

  function openText(from: 'file' | 'text', label: string, content: string) {
    setUsed(from)
    setTooLarge(content.length > MAX_LENGTH)
    if (content.length <= MAX_LENGTH) onOpen({ label, content })
  }

  async function openFile(file: File | null | undefined) {
    if (!file) return
    if (file.size > 4 * MAX_LENGTH) {
      // Not even read: a video dropped by mistake.
      setUsed('file')
      setTooLarge(true)
      return
    }
    openText('file', `File ${file.name}`, await file.text())
  }

  function drop(event: DragEvent) {
    event.preventDefault()
    setIsOver(false)
    void openFile(event.dataTransfer.files[0])
  }

  /** Next to what was used, so that it is seen without scrolling. */
  const errorOf = (source: typeof used) => used === source && <ErrorNote error={tooLarge ? new Error('This is not a DCX Ops export: it is larger than 20 MB.') : error} />

  return (
    <Panel title="1. The export" hint="Made on the other PC with General / Settings, Export. Use one of the three">
      <Stack gap="md">
        <Stack gap="xs">
          <div
            className={isOver ? 'drop-zone over' : 'drop-zone'}
            onDragOver={(event) => {
              event.preventDefault() // without this the browser opens the file itself
              setIsOver(true)
            }}
            onDragLeave={() => setIsOver(false)}
            onDrop={drop}
          >
            <FileButton onChange={openFile} accept=".json,application/json">
              {(props) => (
                <Button {...props} loading={isOpening && used === 'file'}>
                  Choose a file…
                </Button>
              )}
            </FileButton>
            <Text fz="sm">or drop it here. It comes from the PC this browser runs on.</Text>
          </div>
          {errorOf('file')}
        </Stack>

        <Divider label="or paste it" />
        <Stack gap="xs">
          <JsonBox
            ref={box}
            aria-label="The export as text"
            placeholder={'{\n  "format": "dcx-ops-export",\n  …'}
            onInput={(event) => setHasText(event.currentTarget.value.length > 0)}
          />
          {errorOf('text')}
          <Group gap="xs">
            <Button
              disabled={!hasText}
              loading={isOpening && used === 'text'}
              onClick={() => openText('text', 'Pasted text', box.current!.value)}
            >
              Use this text
            </Button>
            <Text c="dimmed" fz="xs">
              On the other PC: Export…, Copy JSON.
            </Text>
          </Group>
        </Stack>

        <Divider label="or read it from a path" />
        <form
          onSubmit={(event) => {
            event.preventDefault()
            setUsed('path')
            setTooLarge(false)
            onOpen({ label: path, path })
          }}
        >
          <Stack gap="xs">
            <Group align="flex-end" gap="xs">
              <TextInput
                flex={1}
                miw={280}
                label="Path of the file on the PC where DCX Ops runs"
                placeholder="~/Desktop/dcx-ops-export.json"
                value={path}
                onChange={(event) => setPath(event.currentTarget.value)}
                autoComplete="off"
                spellCheck={false}
              />
              <Button type="submit" variant="default" disabled={!path.trim()} loading={isOpening && used === 'path'}>
                Open
              </Button>
            </Group>
            {errorOf('path')}
          </Stack>
        </form>
      </Stack>
    </Panel>
  )
}
