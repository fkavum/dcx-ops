import { Button, Checkbox, Group, NumberInput, Select, SimpleGrid, Stack, Switch, Text, TextInput } from '@mantine/core'
import { useEffect } from 'react'
import { useProjectForm } from '../../../api/projectForm'
import type { AppConfig, LogAlertConfig, NotifyConfig } from '../../../api/types'
import { FormDialog } from '../../../components/FormDialog'
import { NotifyToggle } from '../../../components/NotifyToggle'
import { SaveBar } from '../../../components/SaveBar'
import { describeScope, readyMade, sourcesOf } from './api'
import { RuleTrial } from './RuleTrial'

interface AlertDialogProps {
  config: AppConfig
  project: string
  /** Missing: a new one. */
  rule?: LogAlertConfig
  /** For a new one: what is known already, e.g. from a search. */
  start?: Partial<LogAlertConfig>
  onClose: () => void
  onSaved?: () => void
}

const empty = {
  name: '',
  enabled: true,
  service: '',
  environment: '',
  source: '',
  pattern: '',
  regex: false,
  matchCase: false,
  ignore: '',
  count: 1 as number | string,
  withinMinutes: 1 as number | string,
  cooldownMinutes: 10 as number | string,
  severity: 'problem' as LogAlertConfig['severity'],
  notify: null as NotifyConfig | null,
}
type Values = typeof empty

const toValues = (rule: Partial<LogAlertConfig>): Values => ({
  ...empty,
  ...rule,
  service: rule.service ?? '',
  environment: rule.environment ?? '',
  source: rule.source ?? '',
  ignore: rule.ignore ?? '',
  notify: rule.notify ?? null,
})

/** What is the default leaves the file. */
const toFields = (values: Values) => ({
  ...values,
  enabled: values.enabled ? null : false,
  count: values.count === 1 ? null : values.count,
  withinMinutes: values.withinMinutes === 1 ? null : values.withinMinutes,
  cooldownMinutes: values.cooldownMinutes === 10 ? null : values.cooldownMinutes,
  severity: values.severity === 'problem' ? null : values.severity,
})

/** A rule: which logs, what to look for, when there is a message. With a trial on real lines, so that nobody saves it blind. */
export function AlertDialog({ config, project: projectId, rule, start, onClose, onSaved }: AlertDialogProps) {
  const project = config.projects.find(({ id }) => id === projectId)!
  const form = useProjectForm({
    project: projectId,
    place: rule ? ['logAlerts', rule.name] : ['logAlerts'],
    isNew: !rule,
    initial: rule ? toValues(rule) : { ...empty, notify: { enabled: true } as NotifyConfig | null },
    toFields,
    onSaved,
  })
  const { values, errorOf, set } = form

  // Not as the initial values: with these the form can be saved as it is.
  useEffect(() => {
    if (!rule && start) set(start as Partial<Values>)
    // oxlint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  const place = project.services.find(({ name }) => name === values.service)?.environments.find(({ environment }) => environment.toLowerCase() === values.environment.toLowerCase())
  const sources = place?.logSources.map(({ name }) => name) ?? []
  const watched = sourcesOf(project, values)
  const shown = ['name', 'service', 'environment', 'source', 'pattern', 'ignore', 'count', 'withinMinutes', 'cooldownMinutes']

  return (
    <FormDialog title={rule ? `Edit the alert ${rule.name}` : `New log alert for ${project.name}`} size="xl" dirty={form.dirty} onClose={onClose}>
      <form
        onSubmit={(event) => {
          event.preventDefault()
          if (form.canSave) void form.save().then(onClose, () => {})
        }}
      >
        <Stack gap="sm">
          {!rule && (
            <Group gap={6}>
              <Text fz="xs" c="dimmed">
                Begin with
              </Text>
              {readyMade.map(({ title, rule: ready }) => (
                <Button key={title} size="compact-xs" variant="default" onClick={() => set({ ...ready, ignore: ready.ignore ?? '', matchCase: false, count: ready.count ?? 1, withinMinutes: ready.withinMinutes ?? 1 } as Partial<Values>)}>
                  {title}
                </Button>
              ))}
            </Group>
          )}
          <SimpleGrid cols={4} spacing="sm">
            <TextInput data-autofocus label="Name" withAsterisk description="Headline of the messages" placeholder="Errors" value={values.name} error={errorOf('name')} onChange={(event) => set({ name: event.currentTarget.value })} autoComplete="off" />
            <Select
              label="Service"
              description="Whose logs"
              allowDeselect={false}
              data={[{ value: '', label: 'All services' }, ...project.services.map(({ name }) => name)]}
              value={values.service}
              error={errorOf('service')}
              onChange={(service) => set({ service: service ?? '', source: '' })}
            />
            <Select
              label="Environment"
              description="Where"
              allowDeselect={false}
              data={[{ value: '', label: 'All environments' }, ...project.environments.map(({ name }) => name)]}
              value={values.environment}
              error={errorOf('environment')}
              onChange={(environment) => set({ environment: environment ?? '', source: '' })}
            />
            <Select
              label="Log"
              description={values.service && values.environment ? 'One of them, or all' : 'After service and environment'}
              allowDeselect={false}
              disabled={!values.service || !values.environment}
              data={[{ value: '', label: 'All logs' }, ...sources]}
              value={values.source}
              error={errorOf('source')}
              onChange={(source) => set({ source: source ?? '' })}
            />
          </SimpleGrid>
          <Text fz="xs" c={watched.length === 0 ? 'orange' : 'dimmed'}>
            {watched.length === 0
              ? `There is no log source here yet: ${describeScope(values)}.`
              : `Watches ${watched.length === 1 ? 'one log' : `${watched.length} logs, each counted by itself`}: ${watched.slice(0, 6).map(({ service, environment, source }) => `${service} ${source} (${environment})`).join(', ')}${watched.length > 6 ? ', …' : ''}. Sources that are added later belong to it too, when they fit.`}
          </Text>

          <SimpleGrid cols={2} spacing="sm">
            <TextInput
              label="Look for"
              withAsterisk
              description={values.regex ? 'A regular expression' : 'This text, anywhere in a line'}
              placeholder={values.regex ? '\\b(error|exception)\\b' : 'connection refused'}
              value={values.pattern}
              error={errorOf('pattern')}
              onChange={(event) => set({ pattern: event.currentTarget.value })}
              autoComplete="off"
              spellCheck={false}
              styles={{ input: { fontFamily: 'monospace' } }}
            />
            <TextInput
              label="But not"
              description="Lines that also have this do not count"
              placeholder="health check"
              value={values.ignore}
              error={errorOf('ignore')}
              onChange={(event) => set({ ignore: event.currentTarget.value })}
              autoComplete="off"
              spellCheck={false}
              styles={{ input: { fontFamily: 'monospace' } }}
            />
          </SimpleGrid>
          <Group gap="lg">
            <Checkbox label="Regular expressions" checked={values.regex} onChange={(event) => set({ regex: event.currentTarget.checked })} />
            <Checkbox label="Match case" checked={values.matchCase} onChange={(event) => set({ matchCase: event.currentTarget.checked })} />
          </Group>

          <SimpleGrid cols={4} spacing="sm">
            <NumberInput label="Message at" description="Matching lines" min={1} max={10000} allowDecimal={false} value={values.count} error={errorOf('count')} onChange={(count) => set({ count })} />
            <NumberInput label="Within" description="Minutes" min={1} max={1440} allowDecimal={false} value={values.withinMinutes} error={errorOf('withinMinutes')} onChange={(withinMinutes) => set({ withinMinutes })} />
            <NumberInput label="Then silent for" description="Minutes; the rest comes in one message" min={1} max={10080} allowDecimal={false} value={values.cooldownMinutes} error={errorOf('cooldownMinutes')} onChange={(cooldownMinutes) => set({ cooldownMinutes })} />
            <Select
              label="Severity"
              description="How the message looks"
              allowDeselect={false}
              data={[
                { value: 'problem', label: 'Problem' },
                { value: 'info', label: 'Information' },
              ]}
              value={values.severity}
              onChange={(severity) => set({ severity: severity as LogAlertConfig['severity'] })}
            />
          </SimpleGrid>

          <SimpleGrid cols={2} spacing="sm">
            <NotifyToggle
              label="Send a message"
              description="It holds the line and up to three before and after it, so these go to the chat service. Known passwords are masked. Off: matches are only listed here."
              value={values.notify}
              onChange={(notify) => set({ notify })}
            />
            <Switch label="On" description="Off: these logs are not read for it" checked={values.enabled} onChange={(event) => set({ enabled: event.currentTarget.checked })} />
          </SimpleGrid>

          <RuleTrial project={projectId} rule={{ pattern: values.pattern, regex: values.regex, matchCase: values.matchCase, ignore: values.ignore || null, count: values.count, withinMinutes: values.withinMinutes, cooldownMinutes: values.cooldownMinutes }} sources={watched} />

          <SaveBar problem={form.problem(shown)} canSave={form.canSave} saving={form.saving} label={rule ? 'Save' : 'Add'} onCancel={onClose} />
        </Stack>
      </form>
    </FormDialog>
  )
}
