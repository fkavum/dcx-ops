import { Badge } from '@mantine/core'
import { colorOf, useEnvironmentLook, type EnvironmentLook } from './environments'

interface EnvironmentTagProps {
  name: string
  /** Ids of the projects it belongs to: another one may have a different environment of this name. */
  projects?: string[]
  /** How to show it, when that is known; otherwise it is looked up in the config. */
  look?: EnvironmentLook
}

/** Where something runs. Production is the only kind that is filled, so that it is never taken for another. */
export function EnvironmentTag({ name, projects, look }: EnvironmentTagProps) {
  const found = useEnvironmentLook(name, projects)
  const { kind, color } = look ?? found
  return (
    <Badge tt="none" variant={kind === 'production' ? 'filled' : 'light'} color={colorOf({ kind, color })} style={{ flexShrink: 0 }}>
      {name}
    </Badge>
  )
}
