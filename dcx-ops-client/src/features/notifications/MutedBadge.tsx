import { Badge } from '@mantine/core'
import { Link } from 'react-router-dom'
import { useMutes } from '../../api/notifications'
import { describeMute } from './mute'

/** In the header of every page while everything is muted: easily forgotten otherwise. */
export function MutedBadge() {
  const all = useMutes().data?.all
  return all ? (
    <Badge component={Link} to="/general/notifications" color="orange" variant="filled" tt="none" style={{ cursor: 'pointer', flexShrink: 0 }}>
      Notifications muted {describeMute(all)}
    </Badge>
  ) : null
}
