const themeKey = 'tablix_theme';

export type DashboardTheme = 'light' | 'dark';

export function getTheme(): DashboardTheme {
  const stored = localStorage.getItem(themeKey);
  if (stored === 'dark' || stored === 'light') return stored;
  return window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
}

export function applyTheme(theme: DashboardTheme) {
  document.documentElement.setAttribute('data-theme', theme);
}

export function setTheme(theme: DashboardTheme) {
  localStorage.setItem(themeKey, theme);
  applyTheme(theme);
}
