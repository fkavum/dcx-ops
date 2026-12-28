import { Alert, Button, Checkbox, Group, SimpleGrid, Stack, Text, TextInput } from '@mantine/core'
import { useMutation } from '@tanstack/react-query'
import { useState, type ChangeEvent } from 'react'
import type { AppConfig, S3Config } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { NotifyToggle } from '../../components/NotifyToggle'
import { Panel } from '../../components/Panel'
import { useScrollToHash } from '../../components/useScrollToHash'
import { testS3, usePathReport, useSaveS3, type S3Form, type S3TestResult } from './api'

/** The bucket for dumps. Other pages link here with #s3. */
export function S3Panel({ config }: { config: AppConfig }) {
  const save = useSaveS3()
  const test = useMutation({ mutationFn: testS3 })
  const panel = useScrollToHash('s3', usePathReport().isFetched) // its table pushes this panel down when it arrives

  return (
    <div ref={panel}>
      <Panel title="S3 storage" hint="For database dumps; any S3-compatible server">
        <Stack gap="sm">
          {/* A new form when the stored values change, by saving or by hand. */}
          <Form
            key={JSON.stringify(config.s3)}
            stored={config.s3}
            isSaving={save.isPending}
            isTesting={test.isPending}
            onChange={() => {
              save.reset()
              test.reset()
            }}
            onSave={(form) => save.mutate(form)}
            onTest={(form) => test.mutate(form)}
          />
          <ErrorNote error={save.error ?? test.error} />
          {save.data && (
            <Text fz="sm" c={save.data.problem ? 'orange' : 'teal'} role="status">
              {save.data.problem ? `Saved, but S3 stays off: ${save.data.problem}` : 'Saved'}
            </Text>
          )}
          {test.data && !test.isPending && <TestNote result={test.data} />}
        </Stack>
      </Panel>
    </div>
  )
}

interface FormProps {
  stored: S3Config | null
  isSaving: boolean
  isTesting: boolean
  onChange: () => void
  onSave: (form: S3Form) => void
  onTest: (form: S3Form) => void
}

function Form({ stored, isSaving, isTesting, onChange, onSave, onTest }: FormProps) {
  const [form, setForm] = useState({
    endpoint: stored?.endpoint ?? '',
    region: stored?.region ?? 'us-east-1',
    bucket: stored?.bucket ?? '',
    accessKey: '',
    secretKey: '',
    prefix: stored?.prefix ?? '',
    forcePathStyle: stored?.forcePathStyle ?? true,
    notify: stored?.notify ?? null,
  })
  const change = (part: Partial<typeof form>) => {
    setForm((current) => ({ ...current, ...part }))
    onChange()
  }
  const text = (field: 'endpoint' | 'region' | 'bucket' | 'prefix' | 'accessKey' | 'secretKey') => ({
    value: form[field],
    onChange: (event: ChangeEvent<HTMLInputElement>) => change({ [field]: event.currentTarget.value }),
    autoComplete: 'off',
    spellCheck: false,
  })
  // The backend never sends a secret; an untouched field goes back as null, which keeps the stored one.
  const secret = (field: 'accessKey' | 'secretKey') => ({
    ...text(field),
    type: 'password',
    autoComplete: 'new-password',
    placeholder: stored?.[field] ? 'stored; type to replace it' : 'not set',
  })
  const toSend = (): S3Form => ({ ...form, accessKey: form.accessKey || null, secretKey: form.secretKey || null, notify: form.notify ?? { enabled: false } })

  return (
    <form
      onSubmit={(event) => {
        event.preventDefault()
        onSave(toSend())
      }}
    >
      <Stack gap="sm">
        <SimpleGrid cols={2} spacing="sm">
          <TextInput label="Endpoint" description="Empty for Amazon itself" placeholder="https://s3.example.com" {...text('endpoint')} />
          <TextInput label="Region" description="Most other servers take us-east-1" {...text('region')} />
          <TextInput label="Bucket" description="Must exist already" {...text('bucket')} />
          <TextInput label="Prefix" description="Usually empty. Dumps go to mysql/ in the bucket, or below this folder" {...text('prefix')} />
          <TextInput label="Access key" {...secret('accessKey')} />
          <TextInput label="Secret key" {...secret('secretKey')} />
        </SimpleGrid>
        <Checkbox
          label="Path style"
          description="server/bucket instead of bucket.server. On for MinIO and most self-hosted servers"
          checked={form.forcePathStyle}
          onChange={(event) => change({ forcePathStyle: event.currentTarget.checked })}
        />
        <NotifyToggle label="Notify me when it goes down" value={form.notify} onChange={(notify) => change({ notify })} />
        <Group gap="xs">
          <Button type="submit" loading={isSaving}>
            Save
          </Button>
          <Button variant="default" loading={isTesting} onClick={() => onTest(toSend())}>
            Test connection
          </Button>
          <Text c="dimmed" fz="xs">
            The test uses the values above, saved or not, and writes and deletes one small file.
          </Text>
        </Group>
      </Stack>
    </form>
  )
}

const marks = { ok: '✓', failed: '✗', skipped: '–' }
const colors = { ok: 'teal', failed: 'red', skipped: 'dimmed' }

function TestNote({ result }: { result: S3TestResult }) {
  return (
    <Alert color={result.ok ? 'teal' : 'red'} py="xs" role="status" title={result.ok ? 'The connection works' : 'The connection does not work'}>
      {result.checks.map((check) => (
        <Text key={check.name} fz="sm">
          <Text span inherit c={colors[check.state]} fw={600}>
            {marks[check.state]} {check.name}
          </Text>
          {check.message ? `: ${check.message}` : check.state === 'skipped' ? ': not tried' : ''}
        </Text>
      ))}
    </Alert>
  )
}
