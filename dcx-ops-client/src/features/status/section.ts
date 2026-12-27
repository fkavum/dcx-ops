import { lazy } from 'react'
import type { SectionDefinition } from '../../app/sections'

export default [
  { scope: 'general', id: 'status', title: 'Status', order: 5, component: lazy(() => import('./StatusPage')) },
  { scope: 'project', id: 'status', title: 'Status', order: 5, component: lazy(() => import('./ProjectStatusPage')) },
] satisfies SectionDefinition[]
