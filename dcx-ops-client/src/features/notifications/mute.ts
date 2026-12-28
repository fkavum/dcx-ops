import type { Mute } from '../../api/notifications'
import { formatSoon } from '../../components/format'

export const describeMute = ({ until }: Mute) => (until ? `until ${formatSoon(until)}` : 'until you unmute')
