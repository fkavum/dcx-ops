import { lazy } from 'react'
import type { SectionDefinition } from '../../app/sections'

export default {
  scope: 'general',
  id: 'background',
  title: 'Background tasks',
  order: 32,
  component: lazy(() => import('./BackgroundPage')),
} satisfies SectionDefinition
