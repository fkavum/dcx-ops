import type { Problem, StatusEntry } from './api'

/** What it means, for somebody who does not know ssh or docker. The message itself says what was found. */
export const explanations: Partial<Record<Problem, string>> = {
  hostConfig: 'The app needs the address and the user name of the server before it can try anything. Both are in the host’s settings.',
  hostOffline:
    'Nothing answered at the address. Usually the server is switched off, it is in another network (home, office, VPN), or the address or port in the host’s settings is wrong.',
  sshNotSetUp: 'The app logs in to servers with an ssh key of its own, not with yours. “Set up” goes through the steps in order: trust the server, install the key there, test.',
  hostNotTrusted:
    'Every server has a key that proves which machine it is. The app wants you to confirm it once. After that it notices when another machine answers at this address. “Set up” shows the key, and whether this PC already knows it.',
  hostKeyChanged:
    'The app remembers which key the server showed when you trusted it, and now it shows another one. That is normal after the server was reinstalled or replaced. If nobody did that, another machine may be answering at this address: ask before you go on. Until you decide, the app does not log in.',
  keyRefused:
    'Address and network are fine; only the login is missing. The app has a key pair of its own, and the server lets it in when the public half is in its list (~/.ssh/authorized_keys). “Install key” logs in once with the login this PC already has and adds it. GitHub and other git servers have no such list: paste the public key into your account on their website instead. If the key is there already, check the user name in the host’s settings.',
  sshFailed:
    'Something answered, but the connection ended before the login was decided. The server may still be starting, refuse connections from here for a while, or not be an ssh server at all. “Set up” tries again step by step.',
  targetConfig: 'The form of the target still has an empty field or a CHANGE_ME value.',
  program: 'Dumps and restores run the mysql programs on the machine named in the message. Browsing does not need them.',
  docker: 'The database runs in a Docker container, so nothing can reach it before Docker runs. On a Mac or Windows PC that is Docker Desktop.',
  container: 'The database runs in a Docker container, and that container is not running. Its data is still there; it can be used again as soon as the container is started.',
  server: 'The machine can be reached, but no MySQL answers there. It is stopped, still starting, or listens on another address or port than the target says.',
  login: 'MySQL runs and answers. Only the user or the password in the target is wrong, or this user may not log in from here.',
  database: 'Server and login work, so browsing the other databases and restoring a dump into a new one are possible. Only the default database of the target is not there.',
}

export interface NextStep {
  label: string
  to: string
}

/** Where the problem is solved. */
export function nextStep(problem: Problem, item: StatusEntry['item'], databases = '/general/databases'): NextStep | undefined {
  const host = item.host ?? ''
  const hosts = (action: 'setup' | 'edit') => `/general/hosts?${new URLSearchParams({ [action]: host })}`
  switch (problem) {
    case 'hostConfig':
      return { label: 'Complete the host', to: hosts('edit') }
    case 'hostOffline':
      return { label: 'Check its settings', to: hosts('edit') }
    case 'sshNotSetUp':
      return { label: `Set up ${host}`, to: hosts('setup') }
    case 'hostNotTrusted':
      return { label: `Trust ${host}`, to: hosts('setup') }
    case 'hostKeyChanged':
      return { label: 'Look at the new key', to: hosts('setup') }
    case 'keyRefused':
      return { label: 'Install key', to: hosts('setup') }
    case 'sshFailed':
      return { label: `Set up ${host}`, to: hosts('setup') }
    case 'container':
      if (item.serviceProject) return { label: 'Start it in Services', to: `/projects/${item.serviceProject}/services` }
      break
    case 'docker':
    case 'program':
      return undefined
  }
  return { label: 'Edit the target', to: `${databases}?${new URLSearchParams({ edit: item.title })}` }
}
