import { Alert, Button, Select, SimpleGrid, Stack, Text, TextInput } from '@mantine/core'
import { useMutation } from '@tanstack/react-query'
import { toNotifyFields, useProjectForm } from '../../api/projectForm'
import type { EndpointConfig, ProjectConfig } from '../../api/types'
import { EnvironmentTag } from '../../components/EnvironmentTag'
import { ErrorNote } from '../../components/ErrorNote'
import { NotifyToggle } from '../../components/NotifyToggle'
import { SaveBar } from '../../components/SaveBar'
import { FormDialog } from '../../components/FormDialog'
import { testEndpoint } from '../status/api'
import { CertificateToggle } from '../status/NotifyBell'
import { stateColors, stateLabels } from '../status/states'

interface EndpointDialogProps {
  project: ProjectConfig
  environment: string
  /** Missing: a new one. */
  endpoint?: EndpointConfig
  onClose: () => void
}

const isHttps = (kind: EndpointConfig['kind'], url: string) => kind === 'http' && /^\s*https:/i.test(url)

/** A whole number, or what was typed, for the backend to refuse. */
const toNumber = (text: string) => (/^\d+$/.test(text.trim()) ? Number(text) : text.trim() || null)

export function EndpointDialog({ project, environment, endpoint, onClose }: EndpointDialogProps) {
  const list = ['environments', environment, 'endpoints']
  const test = useMutation({ mutationFn: testEndpoint })
  const form = useProjectForm({
    project: project.id,
    place: endpoint ? [...list, endpoint.name] : list,
    isNew: !endpoint,
    initial: {
      name: endpoint?.name ?? '',
      kind: endpoint?.kind ?? ('http' as EndpointConfig['kind']),
      url: endpoint?.url ?? '',
      expectedStatus: String(endpoint?.expectedStatus ?? ''),
      address: endpoint?.address ?? '',
      notify: endpoint?.notify ?? null,
      certificateNotify: endpoint?.certificateNotify ?? null,
    },
    // What the other kind needs is not kept.
    toFields: ({ expectedStatus, url, address, notify, certificateNotify, ...values }) => ({
      ...values,
      url: values.kind === 'http' ? url : null,
      expectedStatus: values.kind === 'http' ? toNumber(expectedStatus) : null,
      address: values.kind === 'tcp' ? address : null,
      notify: toNotifyFields(notify),
      certificateNotify: isHttps(values.kind, url) ? toNotifyFields(certificateNotify) : null,
    }),
  })
  const { values, errorOf } = form
  const set = (part: Partial<typeof values>) => {
    form.set(part)
    test.reset()
  }
  const isHttp = values.kind === 'http'
  const look = project.environments.find(({ name }) => name === environment)

  return (
    <FormDialog
      title={
        <>
          {endpoint ? `Edit ${endpoint.name}` : 'Add an endpoint'} <EnvironmentTag name={environment} look={look} />
        </>
      }
      dirty={form.dirty}
      onClose={onClose}
    >
      <form
        onSubmit={(event) => {
          event.preventDefault()
          if (form.canSave) void form.save().then(onClose, () => {})
        }}
      >
        <Stack gap="sm">
          <SimpleGrid cols={2} spacing="sm">
            <TextInput data-autofocus label="Name" withAsterisk description="A label for the Status page" placeholder="api" value={values.name} error={errorOf('name')} onChange={(event) => set({ name: event.currentTarget.value })} autoComplete="off" />
            <Select
              label="Check"
              description="How to see that it is online"
              allowDeselect={false}
              data={[
                { value: 'http', label: 'A web address answers' },
                { value: 'tcp', label: 'A port is open' },
              ]}
              value={values.kind}
              onChange={(kind) => set({ kind: kind === 'tcp' ? 'tcp' : 'http' })}
            />
          </SimpleGrid>
          {isHttp ? (
            <SimpleGrid cols={2} spacing="sm">
              <TextInput label="Address" withAsterisk description="A health route is better than the front page" placeholder="https://api.example.com/health" value={values.url} error={errorOf('url')} onChange={(event) => set({ url: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
              <TextInput label="Expected status" description="Empty: any 2xx. A WebSocket route answers 400" placeholder="any 2xx" inputMode="numeric" value={values.expectedStatus} error={errorOf('expectedStatus')} onChange={(event) => set({ expectedStatus: event.currentTarget.value })} autoComplete="off" />
            </SimpleGrid>
          ) : (
            <TextInput label="Address" withAsterisk description="Host and port. Not for MySQL: it blocks who only connects and leaves" placeholder="game.example.com:9000" value={values.address} error={errorOf('address')} onChange={(event) => set({ address: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
          )}
          <NotifyToggle label="Notify me when it goes down" value={values.notify} onChange={(notify) => set({ notify })} />
          {isHttps(values.kind, values.url) && <CertificateToggle notify={values.notify} value={values.certificateNotify} onChange={(certificateNotify) => set({ certificateNotify })} />}
          <ErrorNote error={test.error} />
          {test.data && !test.isPending && (
            <Alert color={stateColors[test.data.state]} py="xs" role="status" title={stateLabels[test.data.state]}>
              <Text fz="sm" style={{ overflowWrap: 'anywhere' }}>
                {test.data.message}
                {test.data.latencyMs !== null && ` · ${test.data.latencyMs} ms`}
                {test.data.certificateDays !== null && ` · certificate valid for ${test.data.certificateDays} days`}
              </Text>
            </Alert>
          )}
          <SaveBar problem={form.problem(['name', 'url', 'expectedStatus', 'address'])} canSave={form.canSave} saving={form.saving} label={endpoint ? 'Save' : 'Add'} onCancel={onClose}>
            <Button
              variant="default"
              disabled={!(isHttp ? values.url : values.address).trim()}
              loading={test.isPending}
              title="Checks it once from this PC, saved or not"
              onClick={() => test.mutate({ name: values.name || 'test', kind: values.kind, url: isHttp ? values.url.trim() : null, address: isHttp ? null : values.address.trim(), expectedStatus: isHttp && /^\d+$/.test(values.expectedStatus.trim()) ? Number(values.expectedStatus) : null })}
            >
              Test
            </Button>
          </SaveBar>
        </Stack>
      </form>
    </FormDialog>
  )
}
