import type { CommandConfig, ComposeConfig, ProjectConfig } from '../../../api/types'

// The settings of starting and stopping as they are while they are edited.

/** Texts are "" instead of null. */
export type Texts<T> = { [K in keyof T]: null extends T[K] ? string : T[K] }

export type ComposeForm = Texts<ComposeConfig>
export type CommandForm = Texts<CommandConfig> & { isShell: boolean }

export const toComposeForm = (compose?: ComposeConfig | null): ComposeForm => ({
  files: compose?.files ?? [],
  service: compose?.service ?? '',
  projectName: compose?.projectName ?? '',
  workingDirectory: compose?.workingDirectory ?? '',
  envFile: compose?.envFile ?? '',
  profiles: compose?.profiles ?? [],
  build: compose?.build ?? false,
  env: compose?.env ?? {},
})

export const toCommandForm = (command?: CommandConfig | null): CommandForm => ({
  isShell: !!command?.shell,
  program: command?.program ?? '',
  args: command?.args ?? [],
  shell: command?.shell ?? '',
  workingDirectory: command?.workingDirectory ?? '',
  env: command?.env ?? {},
})

/** Either a program with its arguments or a line for the shell: what the other one holds is not kept. */
export const fromCommandForm = ({ isShell, ...command }: CommandForm) =>
  isShell ? { ...command, program: '', args: [] as string[] } : { ...command, shell: '' }

/** What nearly every project needs; offered as one click when it has none yet. */
export const usualModes = [
  { id: 'docker', name: 'In Docker', runsIn: 'docker' as const, description: 'In containers, which go on when DCX Ops is closed' },
  { id: 'source', name: 'From source', runsIn: 'process' as const, description: 'As processes of the app, which end with it' },
]

/** Scripts that can start or stop something: those that run on this PC. */
export const localScripts = (project: ProjectConfig) =>
  project.scripts.filter((script) => (!script.host || script.host === 'local') && (!script.environment || script.environment.toLowerCase() === 'local'))
