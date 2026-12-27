import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { api } from '../../api/client'
import type { JobInfo, ScriptConfig } from '../../api/types'

// Twins of Features/Scripts/ScriptsController.cs

/** Argument name to value; "true" / "false" for a flag. */
export type ArgValues = Record<string, string>

interface ScriptPreview {
  commandLine: string
  workingDirectory: string
  /** Why it cannot run like this. */
  problem: string | null
}

export interface ScriptRun {
  /** The run itself, or only its start when it runs in a screen session. */
  job: JobInfo
  session: string | null
}

/** The backend builds the text, so what is shown is what runs. */
export function useScriptPreview(project: string | null, script: string, args: ArgValues) {
  return useQuery({
    queryKey: ['scripts', 'preview', project, script, args],
    queryFn: () => api.post<ScriptPreview>('/scripts/preview', { project, script, args }),
    placeholderData: keepPreviousData,
    gcTime: 0,
  })
}

export const runScript = (project: string | null, script: string, args: ArgValues) =>
  api.post<ScriptRun>('/scripts/run', { project, script, args })

export const defaultValues = (script: ScriptConfig): ArgValues =>
  Object.fromEntries(script.args.filter(({ type }) => type !== 'fixed').map((arg) => [arg.name, arg.default ?? (arg.type === 'flag' ? 'false' : '')]))

const ROLE_GROUPS: Partial<Record<ScriptConfig['role'], string>> = {
  runDocker: 'Run and stop',
  runManual: 'Run and stop',
  stop: 'Run and stop',
  logs: 'Run and stop',
  sync: 'Repos',
}

export const groupOf = (script: ScriptConfig) =>
  script.group || ROLE_GROUPS[script.role] || (script.runner === 'screen' ? 'Builds' : 'Tools')
