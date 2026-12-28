import { useEffect, useRef } from 'react'
import { useBlocker } from 'react-router-dom'
import { DiscardQuestion } from './DiscardQuestion'

/**
 * Asks before a page with unsaved changes is left: by a link, the back button, or closing the tab. Put `question` into the page, and call
 * `leave()` right before going away after saving. Only one at a time can be on a page; FormDialog has its own.
 */
export function useUnsavedChanges(dirty: boolean) {
  const saved = useRef(false)
  const blocker = useBlocker(({ currentLocation, nextLocation }) => dirty && !saved.current && currentLocation.pathname !== nextLocation.pathname)

  useEffect(() => {
    if (!dirty) return
    const ask = (event: BeforeUnloadEvent) => event.preventDefault()
    window.addEventListener('beforeunload', ask)
    return () => window.removeEventListener('beforeunload', ask)
  }, [dirty])

  return {
    leave() {
      saved.current = true
    },
    question: <DiscardQuestion opened={blocker.state === 'blocked'} onStay={() => blocker.reset?.()} onDiscard={() => blocker.proceed?.()} />,
  }
}
