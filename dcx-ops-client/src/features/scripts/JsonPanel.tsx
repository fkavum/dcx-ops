import { Button, CopyButton, Group, Stack, Text, Textarea } from '@mantine/core'
import { useState } from 'react'
import { ApiError } from '../../api/client'
import { sendProjectChange } from '../../api/projects'
import { ErrorNote } from '../../components/ErrorNote'

interface JsonPanelProps {
  project: string | null
  /** What the form holds now. */
  json: string
  onApply: (script: Record<string, unknown>) => void
  /** There is text that is not in the form. */
  onPending: (pending: boolean) => void
}

/** The definition as text: to copy it into another project, or to change much at once. */
export function JsonPanel({ project, json, onApply, onPending }: JsonPanelProps) {
  const [text, setText] = useState(json)
  const [checking, setChecking] = useState(false)
  const [error, setError] = useState<Error>()

  async function apply() {
    setChecking(true)
    setError(undefined)
    try {
      onApply(await check(project, text))
    } catch (e) {
      setError(e as Error)
    } finally {
      setChecking(false)
    }
  }

  return (
    <Stack gap="xs">
      <Text fz="xs" c="dimmed">
        Copy it into the editor of another project, or change it here. What is not in it has its default. Values of environment variables are not shown; the fields are explained in
        dcx-ops-manager/docs/project-model.md.
      </Text>
      <Textarea
        aria-label="Definition as JSON"
        autosize
        minRows={12}
        maxRows={26}
        value={text}
        placeholder={'{ "id": "my-script", "path": "tools/my-script.sh" }'}
        onChange={(event) => {
          setText(event.currentTarget.value)
          onPending(event.currentTarget.value !== json)
        }}
        styles={{ input: { fontFamily: 'var(--mantine-font-family-monospace)' } }}
        autoComplete="off"
        spellCheck={false}
      />
      <ErrorNote error={error} />
      <Group gap="xs">
        <Button onClick={apply} loading={checking} disabled={text === json || !text.trim()}>
          Use this
        </Button>
        <CopyButton value={text}>
          {({ copied, copy }) => (
            <Button variant="default" onClick={copy}>
              {copied ? 'Copied' : 'Copy'}
            </Button>
          )}
        </CopyButton>
        <Text fz="xs" c="dimmed">
          It goes into the form; nothing is saved yet.
        </Text>
      </Group>
    </Stack>
  )
}

/** What cannot go into the form is refused here: no JSON, unknown fields, wrong types. Everything else the form shows at its field. */
async function check(project: string | null, text: string): Promise<Record<string, unknown>> {
  let script: unknown
  try {
    script = JSON.parse(text)
  } catch (e) {
    throw new Error(`This is not JSON: ${(e as Error).message}`)
  }

  if (typeof script !== 'object' || script === null || Array.isArray(script)) throw new Error('Paste one script: { "id": …, "path": … }')
  try {
    await sendProjectChange({ project, place: ['scripts'], do: 'add', form: script, validateOnly: true })
  } catch (e) {
    if (!(e instanceof ApiError) || e.fields.length === 0) throw e
    const unreadable = e.fields.filter(({ field, where }) => where === '' && field !== 'id' && field !== 'env')
    if (unreadable.length > 0) throw new Error(unreadable.map(({ field, message }) => `${field}: ${message}.`).join(' '))
  }
  return script as Record<string, unknown>
}
