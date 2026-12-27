import { lazy } from 'react'
import type { SectionDefinition } from '../../app/sections'

export default [
  { scope: 'general', id: 'scripts', title: 'Scripts', order: 25, component: lazy(() => import('./GeneralScripts')) },
  { scope: 'project', id: 'scripts', title: 'Scripts', order: 30, component: lazy(() => import('./ProjectScripts')) },
] satisfies SectionDefinition[]
