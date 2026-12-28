import { lazy } from 'react'
import type { SectionDefinition } from '../../app/sections'

export default [
  { scope: 'general', id: 'projects', title: 'Projects', order: 3, component: lazy(() => import('./ProjectsPage')) },
  { scope: 'project', id: 'environments', title: 'Environments', order: 45, component: lazy(() => import('./EnvironmentsPage')) },
  { scope: 'project', id: 'settings', title: 'Settings', order: 50, component: lazy(() => import('./ProjectSettingsPage')) },
] satisfies SectionDefinition[]
