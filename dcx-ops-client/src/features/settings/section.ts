import { lazy } from 'react'
import type { SectionDefinition } from '../../app/sections'

export default {
  scope: 'general',
  id: 'settings',
  title: 'Settings',
  order: 40,
  component: lazy(() => import('./SettingsPage')),
} satisfies SectionDefinition
