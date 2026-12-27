import { Badge } from '@mantine/core'
import { isProduction } from './environments'

const colors: Record<string, string> = { local: 'gray', dev: 'blue' }

/** Where something runs. Production is the only one that is filled, so that it is never taken for another. */
export function EnvironmentTag({ name }: { name: string }) {
  return (
    <Badge tt="none" variant={isProduction(name) ? 'filled' : 'light'} color={isProduction(name) ? 'red' : (colors[name.toLowerCase()] ?? 'grape')} style={{ flexShrink: 0 }}>
      {name}
    </Badge>
  )
}
