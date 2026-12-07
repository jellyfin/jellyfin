using System;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Server.QuickConnect;

/// <summary>
/// Serves the standalone one-tap Quick Connect approval web page.
/// </summary>
public static class QuickConnectApprovalPage
{
    private const string Html = """
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
  <meta name="apple-mobile-web-app-capable" content="yes">
  <meta name="apple-mobile-web-app-status-bar-style" content="black-translucent">
  <meta name="apple-mobile-web-app-title" content="Quick Connect">
  <meta name="theme-color" content="#101010">
  <title>Quick Connect — Approve Sign-In</title>
  <style>
    :root {
      color-scheme: dark;
      --bg: #101010;
      --surface: #1c1c1e;
      --surface-alt: #242428;
      --border: #323238;
      --text: #f4f4f6;
      --muted: #a1a1aa;
      --accent: #00a4dc;
      --accent-hover: #1ab5eb;
      --success: #22c55e;
      --danger: #ef4444;
      --warning: #f59e0b;
    }
    * { box-sizing: border-box; }
    html, body {
      margin: 0;
      padding: 0;
      background: var(--bg);
      color: var(--text);
      font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, Helvetica, Arial, sans-serif;
      -webkit-font-smoothing: antialiased;
    }
    body {
      min-height: 100dvh;
      display: flex;
      justify-content: center;
      padding: max(18px, env(safe-area-inset-top)) 16px max(24px, env(safe-area-inset-bottom));
    }
    main {
      width: 100%;
      max-width: 480px;
      display: flex;
      flex-direction: column;
      gap: 16px;
    }
    header {
      display: flex;
      align-items: flex-start;
      justify-content: space-between;
      gap: 12px;
      padding: 4px 2px;
    }
    .brand h1 {
      margin: 0;
      font-size: 1.35rem;
      font-weight: 700;
      letter-spacing: -0.01em;
    }
    .brand p {
      margin: 4px 0 0;
      font-size: 0.85rem;
      color: var(--muted);
    }
    .badge {
      display: inline-flex;
      align-items: center;
      padding: 3px 9px;
      border-radius: 999px;
      font-size: 0.72rem;
      font-weight: 600;
      background: rgba(0, 164, 220, 0.14);
      color: #67d4fa;
      border: 1px solid rgba(0, 164, 220, 0.35);
      white-space: nowrap;
    }
    .card {
      background: var(--surface);
      border: 1px solid var(--border);
      border-radius: 14px;
      padding: 16px;
    }
    .card.highlight {
      border-color: var(--accent);
      box-shadow: 0 0 0 1px rgba(0, 164, 220, 0.4);
    }
    .session-bar {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 12px;
      flex-wrap: wrap;
    }
    .session-info strong {
      display: block;
      font-size: 0.95rem;
    }
    .session-info span {
      display: block;
      font-size: 0.8rem;
      color: var(--muted);
      margin-top: 2px;
    }
    .row {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 10px;
    }
    .actions {
      display: flex;
      gap: 10px;
      margin-top: 14px;
    }
    button {
      appearance: none;
      border: 0;
      border-radius: 10px;
      font-size: 0.95rem;
      font-weight: 600;
      padding: 11px 16px;
      cursor: pointer;
      transition: opacity 0.12s ease, background-color 0.12s ease;
      font-family: inherit;
    }
    button:disabled {
      opacity: 0.55;
      cursor: not-allowed;
    }
    .btn-primary {
      background: var(--accent);
      color: #06141b;
      flex: 1;
    }
    .btn-primary:hover:not(:disabled) { background: var(--accent-hover); }
    .btn-secondary {
      background: var(--surface-alt);
      color: var(--text);
      border: 1px solid var(--border);
    }
    .btn-danger {
      background: rgba(239, 68, 68, 0.14);
      color: #fca5a5;
      border: 1px solid rgba(239, 68, 68, 0.35);
    }
    .btn-small {
      padding: 7px 12px;
      font-size: 0.82rem;
    }
    label {
      display: block;
      font-size: 0.85rem;
      color: var(--muted);
      margin-bottom: 6px;
    }
    input {
      width: 100%;
      padding: 11px 12px;
      border-radius: 10px;
      border: 1px solid var(--border);
      background: var(--bg);
      color: var(--text);
      font-size: 1rem;
      font-family: inherit;
    }
    input:focus {
      outline: 2px solid var(--accent);
      border-color: var(--accent);
    }
    .field { margin-bottom: 12px; }
    .banner {
      border-radius: 12px;
      padding: 12px 14px;
      font-size: 0.9rem;
      line-height: 1.4;
      border: 1px solid var(--border);
      background: var(--surface);
    }
    .banner.success {
      background: rgba(34, 197, 94, 0.13);
      border-color: rgba(34, 197, 94, 0.42);
      color: #bbf7d0;
    }
    .banner.error {
      background: rgba(239, 68, 68, 0.13);
      border-color: rgba(239, 68, 68, 0.42);
      color: #fecaca;
    }
    .banner.info {
      background: rgba(245, 158, 11, 0.12);
      border-color: rgba(245, 158, 11, 0.38);
      color: #fde68a;
    }
    .code {
      font-size: 1.75rem;
      font-weight: 800;
      letter-spacing: 0.08em;
      font-variant-numeric: tabular-nums;
      color: #ffffff;
    }
    .device-title {
      font-size: 1rem;
      font-weight: 600;
      margin-top: 6px;
    }
    .meta {
      font-size: 0.83rem;
      color: var(--muted);
      margin-top: 3px;
    }
    .list {
      display: flex;
      flex-direction: column;
      gap: 12px;
    }
    .empty {
      text-align: center;
      color: var(--muted);
      padding: 24px 16px;
      font-size: 0.92rem;
      line-height: 1.5;
    }
    details summary {
      cursor: pointer;
      color: var(--muted);
      font-size: 0.88rem;
      font-weight: 600;
      list-style: none;
    }
    details[open] summary {
      margin-bottom: 12px;
      color: var(--text);
    }
    .hidden { display: none !important; }
  </style>
</head>
<body>
  <main>
    <header>
      <div class="brand">
        <h1 id="server-name">Quick Connect</h1>
        <p id="server-subtitle">Approve a TV or device sign-in in one tap</p>
      </div>
    </header>

    <div id="status-banner" class="banner hidden" role="status"></div>

    <section id="auth-section" class="card hidden">
      <h2 style="margin:0 0 6px;font-size:1.05rem;">Sign in once on this phone</h2>
      <p style="margin:0 0 14px;font-size:0.86rem;color:var(--muted);">
        Your token is stored locally in this browser so future Quick Connect approvals take one tap.
      </p>
      <form id="login-form">
        <div class="field">
          <label for="login-username">Username</label>
          <input id="login-username" name="username" autocomplete="username" required>
        </div>
        <div class="field">
          <label for="login-password">Password</label>
          <input id="login-password" name="password" type="password" autocomplete="current-password">
        </div>
        <button id="login-submit" type="submit" class="btn-primary" style="width:100%;">Sign in</button>
      </form>
    </section>

    <section id="app-section" class="hidden" style="display:flex;flex-direction:column;gap:14px;">
      <div class="card session-bar">
        <div class="session-info">
          <strong id="signed-in-user">Signed in</strong>
          <span id="session-source">Ready to approve</span>
        </div>
        <div style="display:flex;gap:8px;">
          <button id="refresh-btn" type="button" class="btn-secondary btn-small">Refresh</button>
          <button id="signout-btn" type="button" class="btn-secondary btn-small">Sign out</button>
        </div>
      </div>

      <div id="pending-list" class="list"></div>

      <details class="card">
        <summary>Enter code manually</summary>
        <form id="manual-form" style="display:flex;gap:10px;align-items:center;">
          <input id="manual-code" inputmode="numeric" autocomplete="one-time-code" placeholder="6-digit code" maxlength="12" aria-label="6-digit code">
          <button type="submit" class="btn-primary" style="flex:0 0 auto;">Approve</button>
        </form>
      </details>
    </section>
  </main>

  <script>
    (function () {
      'use strict';

      var QC_AUTH_KEY = 'jellyfin_qc_auth';
      var QC_DEVICE_ID_KEY = 'jellyfin_qc_device_id';
      var WEB_CREDS_KEY = 'jellyfin_credentials';

      var apiBase = window.location.pathname.replace(/\/quickconnect\/?$/i, '');
      var urlParams = new URLSearchParams(window.location.search);
      var targetCode = normalizeCode(urlParams.get('code') || '');

      var serverNameEl = document.getElementById('server-name');
      var statusBannerEl = document.getElementById('status-banner');
      var authSectionEl = document.getElementById('auth-section');
      var appSectionEl = document.getElementById('app-section');
      var signedInUserEl = document.getElementById('signed-in-user');
      var sessionSourceEl = document.getElementById('session-source');
      var pendingListEl = document.getElementById('pending-list');
      var loginFormEl = document.getElementById('login-form');
      var loginSubmitEl = document.getElementById('login-submit');
      var manualFormEl = document.getElementById('manual-form');
      var manualCodeEl = document.getElementById('manual-code');
      var refreshBtnEl = document.getElementById('refresh-btn');
      var signoutBtnEl = document.getElementById('signout-btn');

      var publicInfo = { Id: '', ServerName: 'Quick Connect' };
      var activeSession = null;
      var pollTimer = null;
      var skipWebSession = false;
      var resolvedTargetCodes = {};

      function normalizeCode(raw) {
        return String(raw || '').replace(/\s+/g, '').trim();
      }

      function formatCode(raw) {
        var clean = normalizeCode(raw);
        if (clean.length === 6) {
          return clean.slice(0, 3) + ' ' + clean.slice(3);
        }
        return clean;
      }

      function getDeviceId() {
        try {
          var existing = localStorage.getItem(QC_DEVICE_ID_KEY);
          if (existing) {
            return existing;
          }
          var generated = (window.crypto && crypto.randomUUID)
            ? crypto.randomUUID()
            : ('qc-' + Math.random().toString(36).slice(2) + Date.now().toString(36));
          localStorage.setItem(QC_DEVICE_ID_KEY, generated);
          return generated;
        } catch (err) {
          return 'jellyfin-quickconnect-browser';
        }
      }

      function buildAuthHeader(token) {
        var base = 'MediaBrowser Client="Jellyfin QuickConnect", Device="Mobile Browser", DeviceId="' + getDeviceId() + '", Version="1.0"';
        return token ? (base + ', Token="' + token + '"') : base;
      }

      function showBanner(message, kind) {
        if (!message) {
          statusBannerEl.className = 'banner hidden';
          statusBannerEl.textContent = '';
          return;
        }
        statusBannerEl.className = 'banner ' + (kind || 'info');
        statusBannerEl.textContent = message;
      }

      function relativeTime(isoString) {
        var parsed = Date.parse(isoString);
        if (!Number.isFinite(parsed)) {
          return '';
        }
        var diffSeconds = Math.max(0, Math.round((Date.now() - parsed) / 1000));
        if (diffSeconds < 5) {
          return 'just now';
        }
        if (diffSeconds < 60) {
          return diffSeconds + 's ago';
        }
        var diffMinutes = Math.floor(diffSeconds / 60);
        return diffMinutes + 'm ago';
      }

      async function apiFetch(path, options, token) {
        var headers = new Headers((options && options.headers) || {});
        headers.set('Authorization', buildAuthHeader(token));
        if (options && options.body && !headers.has('Content-Type')) {
          headers.set('Content-Type', 'application/json');
        }
        var opts = Object.assign({}, options || {}, { headers: headers });
        return fetch(apiBase + path, opts);
      }

      function readWebCredentials() {
        if (skipWebSession) {
          return null;
        }
        try {
          var raw = localStorage.getItem(WEB_CREDS_KEY);
          if (!raw) {
            return null;
          }
          var parsed = JSON.parse(raw);
          var servers = Array.isArray(parsed && parsed.Servers)
            ? parsed.Servers
            : (Array.isArray(parsed && parsed.servers) ? parsed.servers : []);
          var withTokens = servers.filter(function (s) {
            return Boolean(s && (s.AccessToken || s.accessToken));
          });
          if (withTokens.length === 0) {
            return null;
          }
          var matched = withTokens.find(function (s) {
            var sid = s.Id || s.id;
            return publicInfo.Id && sid && sid.toLowerCase() === String(publicInfo.Id).toLowerCase();
          }) || withTokens[0];
          return {
            token: matched.AccessToken || matched.accessToken,
            source: 'web'
          };
        } catch (err) {
          return null;
        }
      }

      function readStandaloneCredentials() {
        try {
          var raw = localStorage.getItem(QC_AUTH_KEY);
          if (!raw) {
            return null;
          }
          var parsed = JSON.parse(raw);
          if (!parsed || !parsed.token) {
            return null;
          }
          return {
            token: parsed.token,
            username: parsed.username || '',
            source: 'standalone'
          };
        } catch (err) {
          return null;
        }
      }

      async function validateToken(candidate) {
        if (!candidate || !candidate.token) {
          return null;
        }
        try {
          var resp = await apiFetch('/Users/Me', { method: 'GET' }, candidate.token);
          if (!resp.ok) {
            return null;
          }
          var user = await resp.json();
          return {
            token: candidate.token,
            source: candidate.source,
            username: (user && (user.Name || user.name)) || candidate.username || 'User',
            userId: (user && (user.Id || user.id)) || ''
          };
        } catch (err) {
          return null;
        }
      }

      async function loadPublicInfo() {
        try {
          var resp = await fetch(apiBase + '/System/Info/Public');
          if (resp.ok) {
            var info = await resp.json();
            publicInfo.Id = info.Id || info.id || '';
            publicInfo.ServerName = info.ServerName || info.serverName || 'Quick Connect';
            serverNameEl.textContent = publicInfo.ServerName + ' Quick Connect';
            document.title = publicInfo.ServerName + ' — Quick Connect';
          }
        } catch (err) {
          // Non-fatal; defaults remain.
        }
      }

      async function resolveSession() {
        var webCandidate = readWebCredentials();
        var session = await validateToken(webCandidate);
        if (!session) {
          var standaloneCandidate = readStandaloneCredentials();
          session = await validateToken(standaloneCandidate);
          if (!session && standaloneCandidate) {
            try {
              localStorage.removeItem(QC_AUTH_KEY);
            } catch (err) {
              // Ignore storage errors.
            }
          }
        }
        activeSession = session;
        renderAuthState();
      }

      function renderAuthState() {
        stopPolling();
        if (!activeSession) {
          appSectionEl.classList.add('hidden');
          authSectionEl.classList.remove('hidden');
          return;
        }
        authSectionEl.classList.add('hidden');
        appSectionEl.classList.remove('hidden');
        signedInUserEl.textContent = 'Signed in as ' + activeSession.username;
        sessionSourceEl.textContent = activeSession.source === 'web'
          ? 'Using your Jellyfin Web session'
          : 'Saved browser session · checks every 3s';
        refreshPending();
        startPolling();
      }

      function renderPending(items) {
        pendingListEl.textContent = '';

        var normalizedItems = (Array.isArray(items) ? items : []).map(function (item) {
          return {
            code: String(item.Code || item.code || ''),
            deviceName: String(item.DeviceName || item.deviceName || 'Unknown device'),
            appName: String(item.AppName || item.appName || 'Jellyfin Client'),
            appVersion: String(item.AppVersion || item.appVersion || ''),
            dateAdded: String(item.DateAdded || item.dateAdded || '')
          };
        });

        normalizedItems.sort(function (a, b) {
          var aMatch = targetCode && normalizeCode(a.code) === targetCode ? 1 : 0;
          var bMatch = targetCode && normalizeCode(b.code) === targetCode ? 1 : 0;
          return bMatch - aMatch;
        });

        if (targetCode && !resolvedTargetCodes[targetCode]) {
          var hasTarget = normalizedItems.some(function (item) {
            return normalizeCode(item.code) === targetCode;
          });
          if (!hasTarget && !statusBannerEl.classList.contains('success')) {
            showBanner(
              'Code ' + formatCode(targetCode) + ' is not currently pending — it may have expired or already been approved.',
              'info'
            );
          }
        }

        if (normalizedItems.length === 0) {
          var emptyCard = document.createElement('div');
          emptyCard.className = 'card empty';
          emptyCard.textContent = 'No pending sign-in requests right now. Open Swiftfin or Jellyfin on your TV, select Quick Connect, and it will appear here automatically.';
          pendingListEl.appendChild(emptyCard);
          return;
        }

        normalizedItems.forEach(function (item) {
          var isTarget = targetCode && normalizeCode(item.code) === targetCode;
          var card = document.createElement('div');
          card.className = isTarget ? 'card highlight' : 'card';

          var topRow = document.createElement('div');
          topRow.className = 'row';

          var codeEl = document.createElement('div');
          codeEl.className = 'code';
          codeEl.textContent = formatCode(item.code);
          topRow.appendChild(codeEl);

          if (isTarget) {
            var matchBadge = document.createElement('span');
            matchBadge.className = 'badge';
            matchBadge.textContent = 'Requested link';
            topRow.appendChild(matchBadge);
          } else {
            var ageText = relativeTime(item.dateAdded);
            if (ageText) {
              var ageEl = document.createElement('span');
              ageEl.className = 'meta';
              ageEl.textContent = ageText;
              topRow.appendChild(ageEl);
            }
          }

          var titleEl = document.createElement('div');
          titleEl.className = 'device-title';
          titleEl.textContent = item.appName + ' · ' + item.deviceName;

          var metaEl = document.createElement('div');
          metaEl.className = 'meta';
          var parts = [];
          if (item.appVersion) {
            parts.push('v' + item.appVersion);
          }
          var rel = relativeTime(item.dateAdded);
          if (rel) {
            parts.push('requested ' + rel);
          }
          metaEl.textContent = parts.join(' · ');

          var actions = document.createElement('div');
          actions.className = 'actions';

          var approveBtn = document.createElement('button');
          approveBtn.type = 'button';
          approveBtn.className = 'btn-primary';
          approveBtn.textContent = 'Approve';
          approveBtn.addEventListener('click', function () {
            approveRequest(item, approveBtn, denyBtn);
          });

          var denyBtn = document.createElement('button');
          denyBtn.type = 'button';
          denyBtn.className = 'btn-danger';
          denyBtn.textContent = 'Deny';
          denyBtn.addEventListener('click', function () {
            denyRequest(item, approveBtn, denyBtn);
          });

          actions.appendChild(approveBtn);
          actions.appendChild(denyBtn);

          card.appendChild(topRow);
          card.appendChild(titleEl);
          card.appendChild(metaEl);
          card.appendChild(actions);
          pendingListEl.appendChild(card);
        });
      }

      async function refreshPending() {
        if (!activeSession) {
          return;
        }
        try {
          var resp = await apiFetch('/QuickConnect/Pending', { method: 'GET' }, activeSession.token);
          if (resp.status === 401 && resp.headers.get('content-type') && resp.headers.get('content-type').indexOf('text') !== -1) {
            var text = await resp.text();
            if (text.toLowerCase().indexOf('disabled') !== -1) {
              showBanner('Quick Connect is currently disabled on this server.', 'error');
              renderPending([]);
              return;
            }
          }
          if (resp.status === 401 || resp.status === 403) {
            activeSession = null;
            renderAuthState();
            showBanner('Your session expired. Please sign in again.', 'info');
            return;
          }
          if (!resp.ok) {
            showBanner('Could not load pending Quick Connect requests (HTTP ' + resp.status + ').', 'error');
            return;
          }
          var data = await resp.json();
          renderPending(data);
        } catch (err) {
          showBanner('Network error while checking pending requests.', 'error');
        }
      }

      async function approveCode(code, summaryLabel, btnA, btnB) {
        if (!activeSession) {
          return;
        }
        var clean = normalizeCode(code);
        if (!clean) {
          showBanner('Please enter a 6-digit Quick Connect code.', 'error');
          return;
        }
        if (btnA) { btnA.disabled = true; }
        if (btnB) { btnB.disabled = true; }
        try {
          var resp = await apiFetch(
            '/QuickConnect/Authorize?code=' + encodeURIComponent(clean),
            { method: 'POST' },
            activeSession.token
          );
          if (!resp.ok) {
            var errMsg = 'Could not approve code ' + formatCode(clean) + '. Check that it matches your TV and has not expired.';
            showBanner(errMsg, 'error');
            if (btnA) { btnA.disabled = false; }
            if (btnB) { btnB.disabled = false; }
            return;
          }
          resolvedTargetCodes[clean] = true;
          showBanner('Approved ' + summaryLabel + ' (' + formatCode(clean) + '). Your device should sign in momentarily.', 'success');
          await refreshPending();
        } catch (err) {
          showBanner('Network error while approving code.', 'error');
          if (btnA) { btnA.disabled = false; }
          if (btnB) { btnB.disabled = false; }
        }
      }

      async function approveRequest(item, approveBtn, denyBtn) {
        await approveCode(item.code, item.appName + ' on ' + item.deviceName, approveBtn, denyBtn);
      }

      async function denyRequest(item, approveBtn, denyBtn) {
        if (!activeSession) {
          return;
        }
        approveBtn.disabled = true;
        denyBtn.disabled = true;
        var clean = normalizeCode(item.code);
        try {
          var resp = await apiFetch(
            '/QuickConnect/Pending/' + encodeURIComponent(clean),
            { method: 'DELETE' },
            activeSession.token
          );
          if (!resp.ok && resp.status !== 404) {
            showBanner('Could not cancel request ' + formatCode(clean) + ' (HTTP ' + resp.status + ').', 'error');
            approveBtn.disabled = false;
            denyBtn.disabled = false;
            return;
          }
          resolvedTargetCodes[clean] = true;
          showBanner('Cancelled request ' + formatCode(clean) + ' for ' + item.deviceName + '.', 'info');
          await refreshPending();
        } catch (err) {
          showBanner('Network error while cancelling request.', 'error');
          approveBtn.disabled = false;
          denyBtn.disabled = false;
        }
      }

      function startPolling() {
        stopPolling();
        pollTimer = window.setInterval(function () {
          if (document.visibilityState === 'visible') {
            refreshPending();
          }
        }, 3000);
      }

      function stopPolling() {
        if (pollTimer !== null) {
          window.clearInterval(pollTimer);
          pollTimer = null;
        }
      }

      loginFormEl.addEventListener('submit', async function (event) {
        event.preventDefault();
        var username = document.getElementById('login-username').value.trim();
        var password = document.getElementById('login-password').value;
        if (!username) {
          return;
        }
        loginSubmitEl.disabled = true;
        showBanner('', '');
        try {
          var resp = await apiFetch(
            '/Users/AuthenticateByName',
            {
              method: 'POST',
              body: JSON.stringify({ Username: username, Pw: password })
            },
            ''
          );
          if (!resp.ok) {
            showBanner('Sign-in failed. Check your username and password.', 'error');
            loginSubmitEl.disabled = false;
            return;
          }
          var auth = await resp.json();
          var token = auth.AccessToken || auth.accessToken;
          var user = auth.User || auth.user || {};
          var resolvedName = user.Name || user.name || username;
          if (!token) {
            showBanner('Sign-in succeeded without an access token.', 'error');
            loginSubmitEl.disabled = false;
            return;
          }
          try {
            localStorage.setItem(QC_AUTH_KEY, JSON.stringify({
              serverId: publicInfo.Id,
              userId: user.Id || user.id || '',
              username: resolvedName,
              token: token
            }));
          } catch (err) {
            // Continue with in-memory session if storage is blocked.
          }
          document.getElementById('login-password').value = '';
          activeSession = {
            token: token,
            username: resolvedName,
            userId: user.Id || user.id || '',
            source: 'standalone'
          };
          renderAuthState();
        } catch (err) {
          showBanner('Network error while signing in.', 'error');
        } finally {
          loginSubmitEl.disabled = false;
        }
      });

      manualFormEl.addEventListener('submit', function (event) {
        event.preventDefault();
        var code = normalizeCode(manualCodeEl.value);
        approveCode(code, 'code', null, null);
      });

      refreshBtnEl.addEventListener('click', function () {
        refreshPending();
      });

      signoutBtnEl.addEventListener('click', function () {
        skipWebSession = true;
        try {
          localStorage.removeItem(QC_AUTH_KEY);
        } catch (err) {
          // Ignore storage errors.
        }
        activeSession = null;
        showBanner('Signed out of Quick Connect helper.', 'info');
        renderAuthState();
      });

      document.addEventListener('visibilitychange', function () {
        if (document.visibilityState === 'visible' && activeSession) {
          refreshPending();
        }
      });

      if (targetCode) {
        manualCodeEl.value = targetCode;
      }

      loadPublicInfo().then(resolveSession);
    }());
  </script>
</body>
</html>
""";

    /// <summary>
    /// Handles requests for the standalone Quick Connect approval page.
    /// </summary>
    /// <param name="context">The HTTP context.</param>
    /// <returns>A task representing the response write operation.</returns>
    public static Task HandleAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        return context.Response.WriteAsync(Html, Encoding.UTF8, context.RequestAborted);
    }
}
