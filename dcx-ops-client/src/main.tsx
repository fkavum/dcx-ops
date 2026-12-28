import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { createBrowserRouter, RouterProvider } from 'react-router-dom'
import { MantineProvider } from '@mantine/core'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import '@mantine/core/styles.css'
import '@xterm/xterm/css/xterm.css'
import './index.css'
import { App } from './app/App'
import { theme } from './app/theme'

// The backend is on this PC: an error is an answer, not a network hiccup, so no silent retries.
const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })

// One route: the pages have their own <Routes>. This kind of router can ask before a page with unsaved changes is left.
const router = createBrowserRouter([{ path: '*', element: <App /> }])

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <MantineProvider theme={theme} defaultColorScheme="auto">
      <QueryClientProvider client={queryClient}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </MantineProvider>
  </StrictMode>,
)
