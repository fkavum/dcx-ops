import type { NotificationEntry } from '../../api/notifications'

export const severities: Record<NotificationEntry['severity'], { label: string; color: string }> = {
  problem: { label: 'problem', color: 'red' },
  recovered: { label: 'recovered', color: 'teal' },
  info: { label: 'info', color: 'blue' },
}
