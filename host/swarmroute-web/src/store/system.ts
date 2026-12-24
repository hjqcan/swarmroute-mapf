import { create } from 'zustand'
import { devtools, persist } from 'zustand/middleware'

export type Lang = 'zh-CN' | 'en-US'

/** The console's top-level views: the single-run simulator and the MovingAI benchmark comparison. */
export type View = 'simulator' | 'benchmark'

/** System / UI preferences (language, active view). Mirrors gurkirbshmi's system store. */
export interface SystemState {
  lang: Lang
  setLang: (lang: Lang) => void
  view: View
  setView: (view: View) => void
}

export const useSystemState = create<SystemState>()(
  devtools(
    persist(
      (set) => ({
        lang:
          ((typeof window !== 'undefined' ? localStorage.getItem('lang') : null) as Lang | null) ||
          'zh-CN',
        setLang: (lang: Lang) => {
          if (typeof window !== 'undefined') localStorage.setItem('lang', lang)
          set({ lang })
        },
        view: 'simulator',
        setView: (view: View) => set({ view }),
      }),
      {
        name: 'system',
        partialize: (state) => ({ lang: state.lang }),
      }
    )
  )
)
