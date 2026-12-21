import { useEffect, useState } from 'react';
import { Outlet, Navigate, useLocation } from 'react-router-dom';
import ContextBuildNotices from './ContextBuildNotices';
import Navbar from './Navbar';
import SetupWizard from './SetupWizard';
import Sidebar from './Sidebar';

export default function Layout() {
  const apiKey = sessionStorage.getItem('tablix_api_key');
  const location = useLocation();
  const [menuOpen, setMenuOpen] = useState(false);

  useEffect(() => {
    if (!menuOpen) return;

    function handleKeyDown(event: KeyboardEvent) {
      if (event.key === 'Escape') setMenuOpen(false);
    }

    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, [menuOpen]);

  if (!apiKey) return <Navigate to="/login" replace />;

  const mainClassName = location.pathname === '/chat' ? 'app-main app-main-chat' : 'app-main';

  return (
    <div className="app-shell">
      <Sidebar Open={menuOpen} OnNavigate={() => setMenuOpen(false)} />
      {menuOpen && <div className="sidebar-backdrop" role="presentation" onClick={() => setMenuOpen(false)} />}
      <div className="app-workspace">
        <Navbar MenuOpen={menuOpen} OnMenuToggle={() => setMenuOpen(open => !open)} />
        <main className={mainClassName}>
          <Outlet />
        </main>
      </div>
      <SetupWizard />
      <ContextBuildNotices />
    </div>
  );
}
