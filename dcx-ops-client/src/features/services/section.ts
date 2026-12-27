import { lazy } from 'react'
import type { SectionDefinition } from '../../app/sections'

export default {
  scope: 'project',
  id: 'services',
  title: 'Services',
  order: 10,
  component: lazy(() => import('./ServicesPage')),
} satisfies SectionDefinition
