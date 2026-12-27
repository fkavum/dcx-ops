import type { ComponentType } from 'react'
import type { AppConfig, ProjectConfig } from '../api/types'

export interface GeneralSectionProps {
  config: AppConfig
}

export interface ProjectSectionProps {
  config: AppConfig
  project: ProjectConfig
}

interface SectionBase {
  /** Part of the URL. Using the id of a planned section replaces its placeholder. */
  id: string
  title: string
  /** Position in the menu; the planned sections use 10, 20, 30, 40. */
  order: number
}

export type GeneralSection = SectionBase & { scope: 'general'; component: ComponentType<GeneralSectionProps> }
export type ProjectSection = SectionBase & { scope: 'project'; component: ComponentType<ProjectSectionProps> }
export type SectionDefinition = GeneralSection | ProjectSection

/** The agreed menu. A section without a component here shows a placeholder until a feature provides it. */
interface PlannedSection extends SectionBase {
  scope: 'general' | 'project'
  summary: string
}

const planned: PlannedSection[] = [
  { scope: 'general', id: 'hosts', title: 'Hosts / SSH', order: 10, summary: "The app's own ssh key and config, and a connection test per host." },
  { scope: 'general', id: 'databases', title: 'Databases', order: 20, summary: 'Dump and restore every configured MySQL target, with S3 storage.' },
  { scope: 'general', id: 'jobs', title: 'Jobs', order: 30, summary: 'Running jobs and history.' },
  { scope: 'general', id: 'settings', title: 'Settings', order: 40, summary: 'Config file and tools.' },
  { scope: 'project', id: 'services', title: 'Services', order: 10, summary: 'Start and stop the services of this project on this PC.' },
  { scope: 'project', id: 'logs', title: 'Logs', order: 20, summary: 'Live logs, local and remote, side by side.' },
  { scope: 'project', id: 'scripts', title: 'Scripts', order: 30, summary: "Run this project's scripts, here or on a remote host." },
  { scope: 'project', id: 'databases', title: 'Databases', order: 40, summary: "Dump and restore this project's databases." },
]

// Every src/features/<name>/section.ts is picked up here, so adding a feature edits no shared file.
const modules = import.meta.glob<{ default: SectionDefinition | SectionDefinition[] }>('../features/*/section.ts', {
  eager: true,
})
const provided = Object.values(modules).flatMap((module) => module.default)

export type MenuEntry<T extends SectionDefinition> = SectionBase & { summary?: string; component?: T['component'] }

function menu<T extends SectionDefinition>(scope: T['scope']): MenuEntry<T>[] {
  const sections = provided.filter((section): section is T => section.scope === scope)
  const missing = planned.filter((plan) => plan.scope === scope && !sections.some((section) => section.id === plan.id))
  return [...sections, ...missing].sort((a, b) => a.order - b.order)
}

export const generalMenu = menu<GeneralSection>('general')
export const projectMenu = menu<ProjectSection>('project')
