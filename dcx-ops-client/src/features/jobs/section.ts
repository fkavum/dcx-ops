import { lazy } from 'react'
import type { SectionDefinition } from '../../app/sections'

export default {
  scope: 'general',
  id: 'jobs',
  title: 'Jobs',
  order: 30,
  component: lazy(() => import('./JobsPage')),
} satisfies SectionDefinition
