import { lazy } from 'react'
import type { SectionDefinition } from '../../app/sections'

export default [
  { scope: 'project', id: 'logs', title: 'Logs', order: 20, component: lazy(() => import('./ProjectLogsPage')) },
  { scope: 'general', id: 'logs', title: 'Logs', order: 15, component: lazy(() => import('./GeneralLogsPage')) },
] satisfies SectionDefinition[]
