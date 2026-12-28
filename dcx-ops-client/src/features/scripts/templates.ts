import { emptyScript, newArg, type ScriptDraft } from './draft'

/** Made-up scripts that show how things are done; everything in them is to be changed. */
export const templates: { id: string; title: string; summary: string; /** "host": another machine of this config, if there is one. */ create: (host: string | null) => ScriptDraft }[] = [
  {
    id: 'simple',
    title: 'A simple script',
    summary: 'Runs on this PC, with a switch and a dropdown',
    create: () => ({
      ...emptyScript,
      id: 'export-report',
      name: 'Export report',
      description: 'Writes the report of this month',
      group: 'Tools',
      path: 'tools/export-report.sh',
      args: [
        newArg({ name: 'format', type: 'choice', format: '--format={value}', choices: ['csv', 'pdf'], choiceLabels: { csv: 'Table (CSV)', pdf: 'Document (PDF)' }, default: 'csv', required: true }),
        newArg({ name: 'open', type: 'flag', format: '--open', help: 'open it when it is done' }),
      ],
    }),
  },
  {
    id: 'build',
    title: 'A build on another machine',
    summary: 'Runs inside screen on a host, so it goes on without this app',
    create: (host) => ({
      ...emptyScript,
      host,
      id: 'nightly-build',
      name: 'Nightly build',
      description: 'Builds the app on the build machine',
      group: 'Builds',
      path: 'my-app/tools/build.sh',
      runner: 'screen',
      args: [
        newArg({ name: 'version', format: '--version {value}', required: true, help: 'e.g. 1.2.0' }),
        newArg({ name: 'target', type: 'choice', format: '--target {value}', choices: ['android', 'ios'], choiceLabels: { android: 'Android', ios: 'iOS' }, default: 'android', required: true }),
        newArg({ name: 'clean', type: 'flag', format: '--clean', help: 'delete earlier build files first' }),
      ],
    }),
  },
  {
    id: 'careful',
    title: 'Something that changes things',
    summary: 'Only reports unless told otherwise, and asks before it runs',
    create: () => ({
      ...emptyScript,
      id: 'clean-up-uploads',
      name: 'Clean up uploads',
      description: 'Deletes uploaded files that nothing uses',
      group: 'Maintenance',
      path: 'tools/clean-up-uploads.sh',
      confirm: true,
      args: [
        newArg({ name: 'older than', type: 'number', format: '--days={value}', min: 1, default: '30', required: true, help: 'days' }),
        newArg({ name: 'dry run', type: 'flag', format: '--dry-run', default: 'true', help: 'only report; switch off to really do it' }),
        newArg({ name: 'yes', type: 'fixed', format: '--yes' }),
      ],
    }),
  },
]
