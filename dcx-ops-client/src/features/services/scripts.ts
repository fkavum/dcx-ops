import type { ProjectConfig, ScriptConfig, StartModeConfig } from '../../api/types'

const scriptOf = (project: ProjectConfig, id: string | null | undefined) => project.scripts.find((script) => script.id === id)

/** The script that starts the project in this mode, if one does. */
export const runScript = (project: ProjectConfig, mode: StartModeConfig | undefined) => scriptOf(project, mode?.start?.script)
export const stopScript = (project: ProjectConfig) => (project.stop?.kind === 'script' ? scriptOf(project, project.stop.script) : undefined)

/** The modes the project can be started in: by a script, or because a service has a start for it. */
export const modesOf = (project: ProjectConfig) =>
  project.modes.filter(({ id, start }) => start || project.services.some((service) => service.start.some(({ mode }) => mode === id)))

/** What the user can set for a run or stop script. */
export const argsOf = (script: ScriptConfig | undefined, omitted: string[] = []) =>
  (script?.args ?? []).filter(({ name, type }) => !omitted.includes(name) && ['text', 'number', 'choice', 'flag'].includes(type))

/** "In Docker" after another word: "Start in Docker". A name in capitals stays as it is. */
export const inSentence = (name: string) => (/^[A-Z][a-z]/.test(name) ? name[0].toLowerCase() + name.slice(1) : name)
