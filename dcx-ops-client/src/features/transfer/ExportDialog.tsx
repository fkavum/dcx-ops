import { Alert, Button, Code, Divider, Group, Modal, Stack, Text, TextInput } from '@mantine/core'
import { useMutation } from '@tanstack/react-query'
import { useState } from 'react'
import { ApiError } from '../../api/client'
import { ErrorNote } from '../../components/ErrorNote'
import { FolderField } from '../../components/FolderField'
import { downloadExport, exportText, useExportSummary, writeExport, type ExportSummary } from './api'
import { describe } from './describe'
import { JsonBox } from './JsonBox'
import { ReviewList } from './ReviewList'
import './transfer.css'

export function ExportDialog({ opened, onClose }: { opened: boolean; onClose: () => void }) {
  return (
    <Modal opened={opened} onClose={onClose} title="Export the setup" size="lg" centered>
      <ExportForm onClose={onClose} />
    </Modal>
  )
}

function defaultName() {
  const now = new Date()
  const pad = (n: number) => String(n).padStart(2, '0')
  return `dcx-ops-export-${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}.json`
}

function ExportForm({ onClose }: { onClose: () => void }) {
  const summary = useExportSummary()
  const [folder, setFolder] = useState('~/Desktop')
  const [fileName, setFileName] = useState(defaultName)
  const write = useMutation({ mutationFn: (overwrite: boolean) => writeExport({ folder, fileName, overwrite }) })
  const download = useMutation({ mutationFn: () => downloadExport(fileName) })
  const [json, setJson] = useState<string>()
  const show = useMutation({ mutationFn: exportText, onSuccess: setJson })
  const copy = useMutation({
    mutationFn: async () => {
      const text = await exportText()
      try {
        await navigator.clipboard.writeText(text)
        return true
      } catch {
        setJson(text) // the browser did not allow it: then by hand
        return false
      }
    },
  })
  const alreadyThere = write.error instanceof ApiError && write.error.status === 409 && write.error.message.includes('already there')

  if (write.data) {
    return (
      <Stack gap="sm">
        <Text fz="sm">Written:</Text>
        <Code block>{write.data.path}</Code>
        <Text fz="sm">On the other PC: start DCX Ops, then General / Settings, Import…</Text>
        <Group justify="flex-end">
          <Button onClick={onClose}>Close</Button>
        </Group>
      </Stack>
    )
  }

  return (
    <form
      onSubmit={(event) => {
        event.preventDefault()
        write.mutate(false)
      }}
    >
      <Stack gap="sm">
        <Text fz="sm">The file contains the keys and passwords as they are.</Text>
        {summary.data && <Contents summary={summary.data} />}
        <Group gap="xs">
          <Button variant="default" loading={copy.isPending} onClick={() => copy.mutate()}>
            Copy JSON
          </Button>
          <Button variant="default" loading={show.isPending} onClick={() => (json === undefined ? show.mutate() : setJson(undefined))}>
            {json === undefined ? 'Show JSON' : 'Hide JSON'}
          </Button>
          <Text fz="xs" c="dimmed" role="status">
            {copy.data === true
              ? 'Copied. Paste it on the other PC: General / Settings, Import…'
              : copy.data === false
                ? 'The browser did not allow it. Click into the text and copy it yourself.'
                : 'To paste it on the other PC, without a file.'}
          </Text>
        </Group>
        {json !== undefined && <JsonBox readOnly aria-label="The export as text" defaultValue={json} onFocus={(event) => event.currentTarget.select()} />}
        <Divider label="or as a file" />
        <FolderField
          label="Folder"
          description="An existing folder on this PC"
          placeholder="~/Desktop"
          value={folder}
          onChange={(path) => {
            setFolder(path)
            write.reset()
          }}
        />
        <TextInput
          label="File name"
          value={fileName}
          onChange={(event) => {
            setFileName(event.currentTarget.value)
            write.reset()
          }}
          autoComplete="off"
          spellCheck={false}
        />
        {alreadyThere ? (
          <Alert color="orange" py="xs" role="alert">
            {write.error!.message}. Replace it?
          </Alert>
        ) : (
          <ErrorNote error={write.error ?? download.error ?? copy.error ?? show.error ?? summary.error} />
        )}
        <Group justify="flex-end" gap="xs">
          <Button variant="default" onClick={onClose}>
            Cancel
          </Button>
          <Button variant="default" disabled={!fileName.trim()} loading={download.isPending} onClick={() => download.mutate()}>
            Download in the browser
          </Button>
          {alreadyThere ? (
            <Button color="red" loading={write.isPending} onClick={() => write.mutate(true)}>
              Overwrite
            </Button>
          ) : (
            <Button type="submit" disabled={!folder.trim() || !fileName.trim()} loading={write.isPending}>
              Export
            </Button>
          )}
        </Group>
      </Stack>
    </form>
  )
}

function Contents({ summary }: { summary: ExportSummary }) {
  return (
    <>
      <Text fz="sm">{describe(summary)}</Text>
      {summary.review.length > 0 && (
        <div>
          <Text fz="sm" fw={600} c="orange">
            {summary.review.length} that may need a look on the other PC
          </Text>
          <div style={{ maxHeight: 160, overflow: 'auto' }}>
            <ReviewList items={summary.review} />
          </div>
        </div>
      )}
    </>
  )
}
