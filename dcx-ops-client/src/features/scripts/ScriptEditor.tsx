import { Autocomplete, Button, Checkbox, Group, Menu, SegmentedControl, Select, SimpleGrid, Stack, Text, Textarea, TextInput, UnstyledButton } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { useProjectForm } from '../../api/projectForm'
import { useRefreshJobs } from '../../api/hooks'
import type { AppConfig, NotifyEnd, ScriptConfig } from '../../api/types'
import { ErrorNote } from '../../components/ErrorNote'
import { FolderField } from '../../components/FolderField'
import { Page } from '../../components/Page'
import { Panel } from '../../components/Panel'
import { SaveBar } from '../../components/SaveBar'
import { SortableList } from '../../components/SortableList'
import { useUnsavedChanges } from '../../components/useUnsavedChanges'
import { VariablesField } from '../../components/VariablesField'
import { JobView } from '../jobs/JobView'
import { toId } from '../projects/api'
import { hostLabel, scriptHostOf, useRefreshSessions } from '../remote-sessions/api'
import { NotifyEndField } from '../remote-sessions/NotifyEndField'
import { RemoteRunView } from '../remote-sessions/RemoteRunView'
import { defaultValue, groupOf, maskSecrets, testRunScript, useScriptFolder, useScriptPreview, type ScriptRequest } from './api'
import { ArgumentCard } from './ArgumentCard'
import { emptyScript, fromJson, newArg, newKey, toDraft, toFields, toJson, toScript, type ArgDraft, type ScriptDraft } from './draft'
import { argTypes, formatFor, hasField } from './formats'
import { JsonPanel } from './JsonPanel'
import { ScriptForm } from './ScriptForm'
import { templates } from './templates'
import { freeId } from './order'
import { WhereItRuns } from './WhereItRuns'

interface ScriptEditorProps {
  config: AppConfig
  project: string | null
  scripts: ScriptConfig[]
  /** Missing: a new one. */
  script?: ScriptConfig
  /** URL of the section. */
  base: string
}

const shownFields = ['id', 'name', 'description', 'group', 'service', 'path', 'windowsPath', 'workingDirectory', 'host', 'environment', 'env', 'args']

/** Defines a script: on the left what it is, on the right the form it will have, the command that comes out, and a test run. */
export function ScriptEditor({ config, project, scripts, script: stored, base }: ScriptEditorProps) {
  const navigate = useNavigate()
  const form = useProjectForm<ScriptDraft>({
    project,
    place: stored ? ['scripts', stored.id] : ['scripts'],
    isNew: !stored,
    initial: toDraft(stored ?? emptyScript),
    toFields,
  })
  const { leave, question } = useUnsavedChanges(form.dirty)
  const draft = form.values
  const script = toScript(draft)
  const host = scriptHostOf(config, project, script)
  const folder = useScriptFolder(project)

  const [view, setView] = useState('form')
  const [jsonPending, setJsonPending] = useState(false)
  /** Counts what replaced everything, for inputs that keep a state of their own. */
  const [replaced, setReplaced] = useState(0)
  const [opened, setOpened] = useState<string[]>([])
  const hasMore = (script: Pick<ScriptDraft, 'workingDirectory' | 'windowsPath' | 'env'>) => !!script.workingDirectory || !!script.windowsPath || Object.keys(script.env).length > 0
  const [showsMore, setShowsMore] = useState(() => hasMore(draft))
  const [removed, setRemoved] = useState<{ arg: ArgDraft; index: number }>()
  const [error, setError] = useState<Error>()

  // By key, so that a value stays while the name is typed. Without one here the default counts, also while that is typed.
  const [entered, setEntered] = useState<Record<string, string>>({})
  const valueOf = (arg: ArgDraft) => entered[arg.key] ?? defaultValue(arg)
  const values = Object.fromEntries(draft.args.filter(({ type }) => hasField(type)).map((arg) => [arg.name.trim(), valueOf(arg)]))
  // One without a name cannot be sent, and is refused anyway.
  const named = Object.fromEntries(Object.entries(values).filter(([name]) => name))
  const request: ScriptRequest = { project, script: stored?.id ?? null, args: maskSecrets(script.args, named), draft: form.form }
  const requestText = JSON.stringify(request)
  const [settledText] = useDebouncedValue(requestText, 250)
  const settled = JSON.parse(settledText) as ScriptRequest
  const preview = useScriptPreview(settled, !!draft.path.trim())
  const isCurrent = requestText === settledText && preview.isSuccess && !preview.isPlaceholderData

  /** For the test run; until it is changed there, as the definition says. */
  const [chosen, setChosen] = useState<NotifyEnd>()
  const notify = chosen ?? draft.notifyEnd
  const [run, setRun] = useState<{ host: string; session: string | null; jobId: string }>()
  const refreshJobs = useRefreshJobs()
  const refreshSessions = useRefreshSessions()

  async function testRun() {
    const { job, session } = await testRunScript({ ...settled, args: named, notify })
    const secrets = draft.args.filter(({ type }) => type === 'secret').map(({ key }) => key)
    setEntered((current) => Object.fromEntries(Object.entries(current).filter(([key]) => !secrets.includes(key))))
    void refreshJobs()
    if (script.runner === 'screen') void refreshSessions(host)
    setRun({ host, session, jobId: job.id })
  }

  function replaceAll(next: ScriptDraft) {
    form.set(next)
    setEntered({})
    setOpened([])
    setRemoved(undefined)
    setReplaced(replaced + 1)
    setShowsMore(hasMore(next))
    showView('form')
  }

  function showView(next: string) {
    setView(next)
    setJsonPending(false)
  }

  const setArgs = (args: ArgDraft[]) => form.set({ args })
  const changeArg = (key: string, part: Partial<ArgDraft>) => {
    setArgs(draft.args.map((arg) => (arg.key === key ? { ...arg, ...part } : arg)))
    if (part.type || part.multiple !== undefined || part.default !== undefined) setEntered(Object.fromEntries(Object.entries(entered).filter(([other]) => other !== key)))
  }
  function addArg(arg: ArgDraft, index = draft.args.length) {
    setArgs(draft.args.toSpliced(index, 0, arg))
    setOpened([...opened, arg.key])
  }
  const isTaken = (name: string) => draft.args.some((arg) => arg.name.trim() === name)

  const takenIds = scripts.map(({ id }) => id)
  const idFor = (name: string) => (toId(name) ? freeId(toId(name), takenIds) : '')

  async function save() {
    setError(undefined)
    try {
      await form.save()
      leave()
      navigate(`${base}/${encodeURIComponent(draft.id.trim())}`)
    } catch (e) {
      setError(e as Error)
    }
  }

  const text = (field: 'name' | 'description' | 'id' | 'workingDirectory') => ({
    value: draft[field] ?? '',
    error: form.errorOf(field),
    autoComplete: 'off',
    spellCheck: false,
  })
  const previewed = isCurrent ? preview.data : undefined
  const notFound = previewed?.fields.find(({ field }) => field === 'path' || field === 'windowsPath')?.message
  const problem = jsonPending ? { message: 'The JSON was changed: click “Use this”, or go back to the form without it.', isShown: false } : form.problem(shownFields)
  // Nothing changed: saving is allowed, and writes nothing.
  const canSave = !jsonPending && (form.canSave || (!!stored && !form.dirty))
  const groups = [...new Set(scripts.map(groupOf))]
  const lists = config.projects.find(({ id }) => id === project)?.lists ?? {}
  const services = config.projects.find(({ id }) => id === project)?.services.map(({ name }) => name) ?? []

  return (
    <Page
      fill
      title={stored ? `Edit ${stored.name}` : 'New script'}
      actions={<SegmentedControl size="xs" value={view} onChange={showView} data={[{ value: 'form', label: 'Form' }, { value: 'json', label: 'JSON' }]} />}
    >
      <div className="script-editor">
        <form
          className="script-editor-side"
          aria-label="Definition"
          onSubmit={(event) => {
            event.preventDefault()
            if (canSave && !form.saving) void save()
          }}
          // Enter adds a choice or picks from a list; it should not save and leave.
          onKeyDown={(event) => event.key === 'Enter' && event.target instanceof HTMLInputElement && event.preventDefault()}
        >
          <div className="script-editor-scroll">
            {view === 'json' ? (
              <Panel title="Definition">
                <JsonPanel project={project} json={form.dirty || stored ? toJson(draft) : ''} onPending={setJsonPending} onApply={(json) => replaceAll(fromJson(json, stored))} />
              </Panel>
            ) : (
              <>
                {!stored && !form.dirty && (
                  <Panel title="Begin with" hint="or fill in the form below">
                    <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="xs">
                      {templates.map(({ id, title, summary, create }) => (
                        <TemplateButton key={id} title={title} summary={summary} onClick={() => replaceAll(withFreeId(create(config.hosts.find(({ kind }) => kind === 'remote')?.name ?? null), takenIds))} />
                      ))}
                      <TemplateButton title="A copied definition" summary="Paste the JSON of a script of another project" onClick={() => setView('json')} />
                    </SimpleGrid>
                  </Panel>
                )}

                <Panel title="Script">
                  <Stack gap="sm">
                    <SimpleGrid cols={2} spacing="sm">
                      <TextInput
                        label="Name"
                        withAsterisk
                        {...text('name')}
                        onChange={({ currentTarget: { value: name } }) => form.set({ name, ...(!stored && draft.id === idFor(draft.name) ? { id: idFor(name) } : {}) })}
                      />
                      <TextInput label="Id" withAsterisk description="In links and names of runs" inputWrapperOrder={['label', 'input', 'description', 'error']} {...text('id')} onChange={(event) => form.set({ id: event.currentTarget.value })} />
                    </SimpleGrid>
                    <Textarea label="Description" autosize minRows={1} {...text('description')} onChange={(event) => form.set({ description: event.currentTarget.value.replaceAll('\n', ' ') })} />
                    <SimpleGrid cols={project === null ? 1 : 2} spacing="sm">
                      <Autocomplete label="Category" description="Its heading in the list; type a new one to add it" placeholder={groupOf({ ...script, group: null })} data={groups} value={draft.group ?? ''} error={form.errorOf('group')} onChange={(group) => form.set({ group })} />
                      {project !== null && (
                        <Select label="About the service" description="Only for information" placeholder="none" clearable data={draft.service && !services.includes(draft.service) ? [...services, draft.service] : services} value={draft.service} error={form.errorOf('service')} onChange={(service) => form.set({ service })} />
                      )}
                    </SimpleGrid>
                  </Stack>
                </Panel>

                <Panel title="File and place">
                  <Stack gap="sm">
                    <WhereItRuns config={config} project={project} script={script} onChange={form.set} error={form.errorOf('host') ?? form.errorOf('environment')} />
                    {draft.runner === 'screen' && (
                      <NotifyEndField
                        label="“Notify me when it ends” is on at first"
                        description="Can be changed for each run"
                        value={draft.notifyEnd}
                        onChange={(notifyEnd) => {
                          form.set({ notifyEnd })
                          setChosen(undefined)
                        }}
                      />
                    )}
                    {host ? (
                      <TextInput
                        label={`Script file on ${hostLabel(host)}`}
                        withAsterisk
                        description={`Starts at the projects root of that host (${config.hosts.find(({ name }) => name === host)?.projectsRoot || 'not set: begin with / or ~/'}), not at the folder of this project`}
                        placeholder="my-app/tools/build.sh"
                        value={draft.path}
                        error={form.errorOf('path')}
                        onChange={(event) => form.set({ path: event.currentTarget.value })}
                        autoComplete="off"
                        spellCheck={false}
                      />
                    ) : (
                      <FolderField files relativeTo={folder} label="Script file" description={`Starts at ${folder?.base ?? 'the folder of the project'}`} placeholder="tools/build.sh" value={draft.path} onChange={(path) => form.set({ path })} error={form.errorOf('path')} />
                    )}
                    {notFound && (
                      <Text c="orange" fz="xs" style={{ overflowWrap: 'anywhere' }}>
                        {notFound}. It can be saved, but not run yet.
                      </Text>
                    )}
                    <Text c="dimmed" fz="xs" mt={-6}>
                      Run with bash, a .py file with python3.
                    </Text>
                  </Stack>
                </Panel>

                <Panel
                  title="Arguments"
                  hint="Passed in this order"
                  flush
                  actions={
                    <Menu position="bottom-end" withinPortal>
                      <Menu.Target>
                        <Button variant="default">Add an argument</Button>
                      </Menu.Target>
                      <Menu.Dropdown>
                        {argTypes.map(({ type, title, summary }) => (
                          <Menu.Item key={type} onClick={() => addArg({ ...newArg({ type, format: formatFor(type, '', type === 'extra' ? '{value}' : '--name={value}') }), hostKey: type === 'hostLabel' ? draft.args.find((arg) => arg.type === 'host')?.key : undefined })}>
                            {title}
                            <Text fz="xs" c="dimmed">
                              {summary}
                            </Text>
                          </Menu.Item>
                        ))}
                      </Menu.Dropdown>
                    </Menu>
                  }
                >
                  <SortableList
                    scope="arguments"
                    items={draft.args}
                    keyOf={({ key }) => key}
                    nameOf={({ name }) => name || 'the argument without a name'}
                    onMove={(key, index) => setArgs(draft.args.filter((arg) => arg.key !== key).toSpliced(index, 0, draft.args.find((arg) => arg.key === key)!))}
                    empty={
                      <Text c="dimmed" fz="sm" p="sm">
                        None: the script runs as it is.
                      </Text>
                    }
                  >
                    {(arg, handle) => {
                      const index = draft.args.indexOf(arg)
                      return (
                        <ArgumentCard
                          key={replaced}
                          script={draft}
                          lists={lists}
                          index={index}
                          preview={preview.data?.arguments[index]?.name === arg.name.trim() ? preview.data.arguments[index] : undefined}
                          handle={handle}
                          opened={opened.includes(arg.key)}
                          onToggle={() => setOpened(opened.includes(arg.key) ? opened.filter((key) => key !== arg.key) : [...opened, arg.key])}
                          onChange={(part) => changeArg(arg.key, part)}
                          onDuplicate={() => {
                            const copy = freeId(`${arg.name} copy`, draft.args.map(({ name }) => name), ' ')
                            addArg({ ...arg, key: newKey(), was: undefined, name: copy, choices: arg.choices.map((choice) => ({ ...choice, key: newKey() })) }, index + 1)
                          }}
                          onRemove={() => {
                            setArgs(draft.args.filter(({ key }) => key !== arg.key))
                            setRemoved({ arg, index })
                          }}
                          errorOf={(field) => form.errorOf(field ? `args[${index}].${field}` : `args[${index}]`) ?? (arg.name.trim() && draft.args.findIndex((other) => other.name.trim() === arg.name.trim()) < index && (!field || field === 'name') ? 'another argument has this name' : undefined)}
                        />
                      )
                    }}
                  </SortableList>
                  {removed && (
                    <Group gap="xs" px="sm" py={6}>
                      <Text fz="xs" c="dimmed">
                        Removed {removed.arg.name || 'an argument'}.
                      </Text>
                      <Button
                        size="compact-xs"
                        variant="subtle"
                        onClick={() => {
                          const { arg, index } = removed
                          setArgs(draft.args.toSpliced(index, 0, isTaken(arg.name) ? { ...arg, name: `${arg.name} 2`, was: undefined } : arg))
                          setRemoved(undefined)
                        }}
                      >
                        Undo
                      </Button>
                    </Group>
                  )}
                </Panel>

                <Panel title="Safety">
                  <Stack gap="xs" align="flex-start">
                    <Checkbox label="Ask before it runs" description="Shows the command and waits for a click" checked={draft.confirm} onChange={(event) => form.set({ confirm: event.currentTarget.checked })} />
                    {!draft.args.some(({ type, format }) => type === 'flag' && format.includes('dry')) && (
                      <Button
                        size="compact-xs"
                        variant="default"
                        onClick={() => addArg(newArg({ name: freeId('dry run', draft.args.map(({ name }) => name), ' '), type: 'flag', format: '--dry-run', default: 'true', help: 'only report; switch off to really do it' }))}
                      >
                        Add a dry-run switch that is on by default
                      </Button>
                    )}
                  </Stack>
                </Panel>

                <Panel
                  title="More"
                  hint="Working directory, environment variables, another file on Windows"
                  actions={
                    !showsMore && (
                      <Button variant="default" onClick={() => setShowsMore(true)}>
                        Show
                      </Button>
                    )
                  }
                  flush={!showsMore}
                >
                  {showsMore && (
                    <Stack gap="sm" key={replaced}>
                      {host ? (
                        <TextInput label="Working directory" placeholder="the folder of the script" {...text('workingDirectory')} onChange={(event) => form.set({ workingDirectory: event.currentTarget.value })} />
                      ) : (
                        <FolderField relativeTo={folder} label="Working directory" placeholder="the folder of the script" value={draft.workingDirectory ?? ''} onChange={(workingDirectory) => form.set({ workingDirectory })} error={form.errorOf('workingDirectory')} />
                      )}
                      <VariablesField label="Environment variables" value={draft.env} onChange={(env) => form.set({ env })} error={form.errorOf('env')} />
                      {!host && (
                        <FolderField files relativeTo={folder} label="Another file on Windows" description="Used instead when this app runs on Windows, e.g. a .cmd" placeholder="none" value={draft.windowsPath ?? ''} onChange={(windowsPath) => form.set({ windowsPath })} error={form.errorOf('windowsPath')} />
                      )}
                    </Stack>
                  )}
                </Panel>
              </>
            )}
          </div>
          <ErrorNote error={error && !problem ? error : undefined} />
          <SaveBar problem={problem} canSave={canSave} saving={form.saving} label={stored ? 'Save' : 'Add script'} onCancel={() => navigate(stored ? `${base}/${stored.id}` : base)} />
        </form>

        <div className="script-editor-side" aria-label="Preview">
          <div className="script-editor-scroll">
            <Text c="dimmed" fz="xs">
              This is how it looks on the Scripts page. Try values: the command below is the one that will run.
            </Text>
            <ScriptForm
              config={config}
              project={project}
              script={script}
              values={values}
              onChange={(name, value) => {
                const arg = draft.args.find((item) => item.name.trim() === name)
                if (arg) setEntered({ ...entered, [arg.key]: value })
              }}
              preview={draft.path.trim() ? preview : { error: null }}
              isCurrent={isCurrent && canSave}
              onRun={testRun}
              notify={notify}
              onNotify={setChosen}
              runLabel="Test run"
              blocked={draft.path.trim() ? undefined : 'Choose the script file first.'}
            >
              <Text c="dimmed" fz="xs">
                {canSave ? 'Really runs it, without saving.' : isCurrent && 'Possible when the definition on the left is right.'}
              </Text>
            </ScriptForm>
            {run && (
              // Shown at once when a run has begun, however long the form is.
              <div className="scripts-output" key={run.jobId} ref={showNow}>
                {run.session ? <RemoteRunView key={run.session} host={run.host} session={run.session} /> : <JobView key={run.jobId} jobId={run.jobId} />}
              </div>
            )}
          </div>
        </div>
      </div>
      {question}
    </Page>
  )
}

function TemplateButton({ title, summary, onClick }: { title: string; summary: string; onClick: () => void }) {
  return (
    <UnstyledButton type="button" className="script-template" onClick={onClick}>
      <Text fz="sm" fw={600}>
        {title}
      </Text>
      <Text fz="xs" c="dimmed">
        {summary}
      </Text>
    </UnstyledButton>
  )
}

const showNow = (element: HTMLDivElement | null) => element?.scrollIntoView({ block: 'nearest' })

const withFreeId = (draft: ScriptDraft, taken: string[]): ScriptDraft => ({ ...draft, id: freeId(draft.id, taken) })
