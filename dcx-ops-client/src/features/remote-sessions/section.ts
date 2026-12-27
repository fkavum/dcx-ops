import { lazy } from 'react'
import type { SectionDefinition } from '../../app/sections'

export default {
  scope: 'general',
  id: 'remote-runs',
  title: 'Remote runs',
  order: 28,
  component: lazy(() => import('./RemoteRunsPage')),
} satisfies SectionDefinition
