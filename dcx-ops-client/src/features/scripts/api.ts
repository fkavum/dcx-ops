import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { api, type FieldError } from '../../api/client'
import type { ChoiceListConfig, JobInfo, NotifyEnd, ScriptArgConfig, ScriptConfig } from '../../api/types'
import { usePathReport } from '../settings/api'
import { hasField } from './formats'

// Twins of Features/Scripts/ScriptsController.cs

/** Argument name to value; "true" / "false" for a flag, a line for each of several values. */
export type ArgValues = Record<string, string>

export interface ArgumentPreview {
  name: string
  /** What it adds to the command line; empty for nothing. */
  text: string
  /** The same with its default, or a made-up value. */
  example: string
  problem: string | null
}

export interface ScriptPreview {
  commandLine: string
  workingDirectory: string
  /** Why it cannot run like this. */
  problem: string | null
  /** The problem again, for the fields of a draft. */
  fields: FieldError[]
  /** In the order of the script; also when it cannot run. */
  arguments: ArgumentPreview[]
}

export interface ScriptRun {
  /** The run itself, or only its start when it runs in a screen session. */
  job: JobInfo
  session: string | null
}

/** A script and the values for its arguments. The draft of the editor goes over the stored script, or is a new one. */
export interface ScriptRequest {
  project: string | null
  script: string | null
  args: ArgValues
  draft?: object
  /** For a run in screen. Missing: as the script says. */
  notify?: NotifyEnd
}

/** The backend builds the text, so what is shown is what runs. */
export function useScriptPreview(request: ScriptRequest, enabled = true) {
  return useQuery({
    queryKey: ['scripts', 'preview', request],
    queryFn: () => api.post<ScriptPreview>('/scripts/preview', request),
    placeholderData: keepPreviousData,
    gcTime: 0,
    enabled,
  })
}

export const runScript = (request: Omit<ScriptRequest, 'draft'>) => api.post<ScriptRun>('/scripts/run', request)

/** Runs the draft without saving it. */
export const testRunScript = (request: ScriptRequest) => api.post<ScriptRun>('/scripts/test-run', request)

/** For a preview, which only says whether a secret is set: the values stay in the form until the run. */
export const maskSecrets = (args: ScriptArgConfig[], values: ArgValues): ArgValues => changeSecrets(args, values, (value) => (value ? '********' : ''))

/** After a run: the next one asks again. */
export const clearSecrets = (args: ScriptArgConfig[], values: ArgValues): ArgValues => changeSecrets(args, values, () => '')

function changeSecrets(args: ScriptArgConfig[], values: ArgValues, change: (value: string) => string): ArgValues {
  const names = new Set(args.filter(({ type }) => type === 'secret').map(({ name }) => name))
  return Object.fromEntries(Object.entries(values).map(([name, value]) => [name, names.has(name) ? change(value) : value]))
}

export const defaultValue = (arg: Pick<ScriptArgConfig, 'type' | 'default'>) => arg.default ?? (arg.type === 'flag' ? 'false' : '')

export const defaultValues = (script: ScriptConfig): ArgValues =>
  Object.fromEntries(script.args.filter(({ type }) => hasField(type)).map((arg) => [arg.name, defaultValue(arg)]))

/** For showing them: an argument that names a list of the project gets its choices, and its label when it has none. The backend does the same (ScriptArgConfig.ChoicesOf). */
export const withLists = (args: ScriptArgConfig[], lists: Record<string, ChoiceListConfig> | undefined): ScriptArgConfig[] =>
  args.map((arg) => {
    if (arg.type !== 'choice' || !arg.list) return arg
    const list = lists?.[arg.list]
    return { ...arg, label: arg.label || list?.label || null, choices: list?.choices ?? [], choiceLabels: list?.choiceLabels ?? {} }
  })

export const groupOf = (script: Pick<ScriptConfig, 'group' | 'runner'>) => script.group || (script.runner === 'screen' ? 'Builds' : 'Tools')

/** Absolute folders on this PC, for FolderField: where the paths of these scripts start, and the root of all projects. */
export function useScriptFolder(project: string | null) {
  const report = usePathReport().data
  const base = report?.entries.find((entry) => entry.kind === 'root' && entry.project === project)?.path
  return report && { base: base ?? report.projectsRoot, root: report.projectsRoot }
}
