import { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import iconImg from '../assets/icon.png';
import Icon, { GitHubIcon } from '../components/Icon';
import { getDisplayServerUrl, setServerUrlOverride } from '../api/client';

export default function LoginPage() {
  const [apiKey, setApiKey] = useState('');
  const [showApiKey, setShowApiKey] = useState(false);
  const [error, setError] = useState('');
  const [serverUrl, setServerUrl] = useState('');
  const [initialServerUrl, setInitialServerUrl] = useState('');
  const navigate = useNavigate();

  useEffect(() => {
    getDisplayServerUrl().then(url => {
      setServerUrl(url);
      setInitialServerUrl(url);
    });
  }, []);

  function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    if (!apiKey.trim()) {
      setError('API key is required.');
      return;
    }
    sessionStorage.setItem('tablix_api_key', apiKey.trim());
    if (serverUrl.trim() !== initialServerUrl.trim()) {
      setServerUrlOverride(serverUrl);
    }
    navigate('/');
  }

  return (
    <div className="login-page">
      <div className="card login-card">
        <div className="login-brand">
          <span className="brand-mark"><img src={iconImg} alt="" /></span>
          <h1>Tablix</h1>
          <p className="muted-text">Database discovery and query platform</p>
        </div>

        <form onSubmit={handleSubmit}>
          <div className="form-group">
            <label htmlFor="login-server-url" title="Tablix server URL used by the dashboard">Server URL</label>
            <input
              id="login-server-url"
              type="url"
              placeholder="http://localhost:9100"
              title="Tablix server URL"
              value={serverUrl}
              onChange={e => setServerUrl(e.target.value)}
            />
          </div>

          <div className="form-group">
            <label htmlFor="login-api-key">API Key</label>
            <div className="input-with-affix">
              <input
                id="login-api-key"
                type={showApiKey ? 'text' : 'password'}
                title="Enter an API key from the ApiKeys list in tablix.json"
                value={apiKey}
                onChange={e => { setApiKey(e.target.value); setError(''); }}
                autoComplete="off"
                autoCapitalize="none"
                spellCheck={false}
                autoFocus
              />
              <button
                type="button"
                className="input-affix-button"
                data-tooltip-key={showApiKey ? 'login.hideKey' : 'login.showKey'}
                aria-label={showApiKey ? 'Hide API key' : 'Show API key'}
                aria-pressed={showApiKey}
                onClick={() => setShowApiKey(previous => !previous)}
              >
                <Icon Name={showApiKey ? 'eyeOff' : 'eye'} Size={17} />
              </button>
            </div>
          </div>

          {error && <p className="error-text login-error">{error}</p>}

          <button type="submit" className="btn-primary login-submit" title="Authenticate with the provided API key">
            Sign In
          </button>
        </form>
      </div>

      <footer className="login-footer">
        <a href="https://github.com/jchristn/Tablix" target="_blank" rel="noopener noreferrer" aria-label="View Tablix on GitHub">
          <GitHubIcon Size={16} />
        </a>
        <span>&copy;2026 Joel Christner</span>
      </footer>
    </div>
  );
}
