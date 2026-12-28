import { useConfig } from '../api/hooks'
import type { AppConfig, EnvironmentConfig, EnvironmentKind } from '../api/types'

/** The order everywhere, and the colour when an environment has none of its own. */
const kindColors: Record<EnvironmentKind, string> = { local: 'gray', development: 'blue', staging: 'violet', production: 'red', other: 'grape' }
const kinds = Object.keys(kindColors) as EnvironmentKind[]

export type EnvironmentLook = Pick<EnvironmentConfig, 'kind' | 'color'>

/** An environment by its name, whatever the case: of one of these projects, else of any. */
export function findEnvironment(config: AppConfig | undefined, name: string, projects: string[] = []): EnvironmentConfig | undefined {
  const all = config?.projects ?? []
  return [...all.filter(({ id }) => projects.includes(id)), ...all]
    .flatMap(({ environments }) => environments)
    .find((environment) => environment.name.toLowerCase() === name.toLowerCase())
}

/** How the environment of this name is shown. */
export function useEnvironmentLook(name: string, projects?: string[]): EnvironmentLook {
  const { data } = useConfig()
  return findEnvironment(data?.config, name, projects) ?? { kind: name.toLowerCase() === 'local' ? 'local' : 'other', color: null }
}

export const colorOf = ({ kind, color }: EnvironmentLook) => color ?? kindColors[kind]

/** Without repeats, whatever the case: by kind, then as they come. */
export function sortEnvironments(config: AppConfig, names: string[]) {
  const found = [...new Map(names.map((name) => [name.toLowerCase(), name] as const)).values()]
  const rank = (name: string) => kinds.indexOf(findEnvironment(config, name)?.kind ?? (name.toLowerCase() === 'local' ? 'local' : 'other'))
  return found.sort((a, b) => rank(a) - rank(b))
}
