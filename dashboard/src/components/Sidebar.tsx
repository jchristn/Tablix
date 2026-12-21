import { Link, NavLink, useLocation } from 'react-router-dom';
import iconImg from '../assets/icon.png';
import Icon, { DiscordIcon, GitHubIcon, type IconName } from './Icon';

interface NavItem {
  To: string;
  Label: string;
  Icon: IconName;
  TooltipKey: string;
}

const groups: { Label: string; Items: NavItem[] }[] = [
  {
    Label: 'Workspace',
    Items: [
      { To: '/', Label: 'Databases', Icon: 'database', TooltipKey: 'nav.databases' },
      { To: '/tables', Label: 'Tables', Icon: 'table', TooltipKey: 'nav.tables' },
      { To: '/query', Label: 'Query', Icon: 'terminal', TooltipKey: 'nav.query' },
      { To: '/chat', Label: 'Chat', Icon: 'chat', TooltipKey: 'nav.chat' },
    ],
  },
  {
    Label: 'Configuration',
    Items: [
      { To: '/models', Label: 'Models', Icon: 'model', TooltipKey: 'nav.models' },
      { To: '/settings', Label: 'Settings', Icon: 'settings', TooltipKey: 'nav.settings' },
    ],
  },
];

interface SidebarProps {
  Open: boolean;
  OnNavigate: () => void;
}

// Titles come from LocalizedTooltipManager through data-tooltip-key, so they follow the selected language.
export default function Sidebar({ Open, OnNavigate }: SidebarProps) {
  const { pathname } = useLocation();

  function isActive(item: NavItem, matched: boolean) {
    return item.To === '/' ? pathname === '/' || pathname.startsWith('/databases') : matched;
  }

  return (
    <aside id="app-sidebar" className={Open ? 'sidebar sidebar-open' : 'sidebar'}>
      <Link to="/" className="sidebar-brand" data-tooltip-key="nav.brand" onClick={OnNavigate}>
        <span className="brand-mark"><img src={iconImg} alt="" /></span>
        <span>Tablix</span>
      </Link>

      <nav className="sidebar-nav" aria-label="Main navigation">
        {groups.map(group => (
          <div key={group.Label} className="sidebar-group">
            <div className="sidebar-group-label">{group.Label}</div>
            {group.Items.map(item => (
              <NavLink
                key={item.To}
                to={item.To}
                data-tooltip-key={item.TooltipKey}
                className={({ isActive: matched }) => isActive(item, matched) ? 'sidebar-link active' : 'sidebar-link'}
                onClick={OnNavigate}
              >
                <Icon Name={item.Icon} />
                <span>{item.Label}</span>
              </NavLink>
            ))}
          </div>
        ))}
      </nav>

      <div className="sidebar-footer">
        <a href="https://github.com/jchristn/Tablix" target="_blank" rel="noopener noreferrer" aria-label="View Tablix on GitHub" data-tooltip-key="nav.github">
          <GitHubIcon />
        </a>
        <a href="https://discord.gg/tRAN8HgvK5" target="_blank" rel="noopener noreferrer" aria-label="Join the Tablix Discord">
          <DiscordIcon />
        </a>
      </div>
    </aside>
  );
}
