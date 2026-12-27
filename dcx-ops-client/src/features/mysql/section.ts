import { lazy } from 'react'
import type { SectionDefinition } from '../../app/sections'

export default [
  { scope: 'general', id: 'databases', title: 'Databases', order: 20, component: lazy(() => import('./DatabasesPage')) },
  { scope: 'project', id: 'databases', title: 'Databases', order: 40, component: lazy(() => import('./DatabasesPage')) },
] satisfies SectionDefinition[]
