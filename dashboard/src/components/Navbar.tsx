import { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { getDisplayServerUrl } from '../api/client';
import { dashboardLanguages, getLanguage, setLanguage, translateTooltip, type DashboardLanguage } from '../i18n';
import { getTheme, setTheme, type DashboardTheme } from '../theme';
import Icon from './Icon';

interface NavbarProps {
  MenuOpen: boolean;
  OnMenuToggle: () => void;
}

export default function Navbar({ MenuOpen, OnMenuToggle }: NavbarProps) {
  const navigate = useNavigate();
  const [serverUrl, setServerUrl] = useState('');
  const [language, setCurrentLanguage] = useState<DashboardLanguage>(() => getLanguage());
  const [theme, setCurrentTheme] = useState<DashboardTheme>(() => getTheme());
  const isDark = theme === 'dark';

  useEffect(() => {
    getDisplayServerUrl().then(setServerUrl);
  }, []);

  function handleLogout() {
    sessionStorage.removeItem('tablix_api_key');
    navigate('/login');
  }

  function handleLanguageChanged(nextLanguage: DashboardLanguage) {
    setLanguage(nextLanguage);
    setCurrentLanguage(nextLanguage);
  }

  function handleThemeToggled() {
    const nextTheme = isDark ? 'light' : 'dark';
    setTheme(nextTheme);
    setCurrentTheme(nextTheme);
  }

  return (
    <header className="topbar">
      <button
        type="button"
        className="topbar-button topbar-menu"
        onClick={OnMenuToggle}
        aria-label={MenuOpen ? 'Close navigation' : 'Open navigation'}
        aria-expanded={MenuOpen}
        aria-controls="app-sidebar"
      >
        <Icon Name="menu" />
      </button>

      <span className="topbar-server" title={translateTooltip('nav.server', language)}>
        <Icon Name="database" Size={14} />
        <span dir="ltr">{serverUrl}</span>
      </span>

      <div className="topbar-actions">
        <select
          className="language-select"
          value={language}
          data-tooltip-key="nav.language"
          aria-label="Dashboard help language"
          onChange={event => handleLanguageChanged(event.target.value as DashboardLanguage)}
        >
          {dashboardLanguages.map(option => (
            <option key={option.Code} value={option.Code}>{option.NativeLabel}</option>
          ))}
        </select>

        <button
          type="button"
          className="topbar-button"
          onClick={handleThemeToggled}
          aria-label={isDark ? 'Switch to light mode' : 'Switch to dark mode'}
          data-tooltip-key="nav.theme"
        >
          <Icon Name={isDark ? 'sun' : 'moon'} />
        </button>

        <button type="button" className="topbar-button" onClick={handleLogout} aria-label="Sign out" data-tooltip-key="nav.logout">
          <Icon Name="signOut" />
        </button>
      </div>
    </header>
  );
}
