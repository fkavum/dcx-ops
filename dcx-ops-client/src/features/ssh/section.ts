import { lazy } from 'react'
import type { SectionDefinition } from '../../app/sections'

export default {
  scope: 'general',
  id: 'hosts',
  title: 'Hosts / SSH',
  order: 10,
  component: lazy(() => import('./HostsPage')),
} satisfies SectionDefinition
