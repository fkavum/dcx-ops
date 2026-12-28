import { lazy } from 'react'
import type { SectionDefinition } from '../../app/sections'

export default {
  scope: 'general',
  id: 'notifications',
  title: 'Notifications',
  order: 34,
  component: lazy(() => import('./NotificationsPage')),
} satisfies SectionDefinition
