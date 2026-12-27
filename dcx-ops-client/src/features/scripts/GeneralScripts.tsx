import type { GeneralSectionProps } from '../../app/sections'
import { ScriptsPage } from './ScriptsPage'

export default function GeneralScripts({ config }: GeneralSectionProps) {
  return <ScriptsPage config={config} project={null} scripts={config.general.scripts} base="/general/scripts" />
}
