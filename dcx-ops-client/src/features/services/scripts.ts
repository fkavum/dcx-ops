import type { ProjectConfig, ScriptArgConfig, ScriptConfig, ScriptRole } from '../../api/types'
import type { StartMode } from './api'

const byRole = (project: ProjectConfig, role: ScriptRole) => project.scripts.find((script) => script.role === role)

export const runScript = (project: ProjectConfig, mode: StartMode) => byRole(project, mode === 'docker' ? 'runDocker' : 'runManual')
export const stopScript = (project: ProjectConfig) => byRole(project, 'stop')

/** The app decides about these itself. */
const isTerminalArg = ({ format }: ScriptArgConfig) => format.startsWith('--terminal') || format === '--dry-run'

/** What the user can set for a run or stop script. */
export const argsOf = (script: ScriptConfig | undefined) =>
  (script?.args ?? []).filter((arg) => !isTerminalArg(arg) && ['text', 'choice', 'flag'].includes(arg.type))
