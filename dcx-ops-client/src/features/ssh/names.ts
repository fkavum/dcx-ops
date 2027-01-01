import type { HostConfig } from '../../api/types'

/** For every place where a machine is chosen: "dev-server (prod)". What is stored and passed is the name alone. */
export const nameWithLabel = ({ name, label }: Pick<HostConfig, 'name' | 'label'>) => (label ? `${name} (${label})` : name)

/** The same for a name that may not be in the config any more. */
export function nameWithLabelOf(hosts: HostConfig[], name: string) {
  const host = hosts.find((item) => item.name === name)
  return host ? nameWithLabel(host) : name
}
