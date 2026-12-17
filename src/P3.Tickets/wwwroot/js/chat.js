(() => {
  'use strict';

  const app = document.getElementById('app');
  const instances = JSON.parse(app.dataset.instances || '[]');
  const origin = location.origin;
  const el = (id) => document.getElementById(id);
  const STORAGE_KEY = 'sesjaId';

  const messageList = el('messages');
  const input = el('message-input');
  const sendButton = el('send');
  const escalateButton = el('escalate');
  const endButton = el('end-chat');

  let sessionId = null;
  let source = null;
  let bubble = null;
  let switching = false;

  el('instance').textContent = origin;

  const setStatus = (text, isError = false) => {
    const w = el('status');
    w.textContent = text;
    w.classList.toggle('error', isError);
  };

  const addLogEntry = (text) => {
    const li = document.createElement('li');
    li.textContent = `${new Date().toLocaleTimeString('pl-PL')} ${text}`;
    const list = el('events');
    list.prepend(li);
    while (list.children.length > 40) list.lastChild.remove();
  };

  const addMessage = (role, text) => {
    const div = document.createElement('div');
    div.className = `message ${role}`;
    div.textContent = text;
    messageList.append(div);
    messageList.scrollTop = messageList.scrollHeight;
    return div;
  };

  const setActive = (active) => {
    input.disabled = !active;
    sendButton.disabled = !active;
    escalateButton.disabled = !active;
    endButton.disabled = !active;
  };

  // Failover po stronie klienta: instancja przestała odpowiadać, więc ta sama sesja otwiera się na kolejnej.
  const failOver = async () => {
    if (switching || !sessionId) return;
    switching = true;
    setStatus('Instancja nie odpowiada — przełączam na kolejną…', true);
    const others = instances.filter((url) => url !== origin);
    for (let attempt = 0; attempt < 20; attempt++) {
      for (const url of others) {
        if (await isAlive(url)) {
          location.href = `${url}/?sesja=${encodeURIComponent(sessionId)}`;
          return;
        }
      }
      await new Promise((r) => setTimeout(r, 1500));
    }
    switching = false;
    setStatus('Żadna instancja nie odpowiada. Spróbuj ponownie za chwilę.', true);
  };

  // Tryb no-cors: wystarczy, że serwer w ogóle odpowiada (odpowiedź jest nieprzejrzysta, ale fetch się nie wywala).
  const isAlive = async (url) => {
    try {
      await fetch(`${url}/zdrowie`, { cache: 'no-store', mode: 'no-cors' });
      return true;
    } catch {
      return false;
    }
  };

  const request = async (path, options = {}) => {
    try {
      return await fetch(path, { credentials: 'same-origin', ...options });
    } catch (e) {
      failOver();
      throw e;
    }
  };

  const sendJson = (path, method, data) =>
    request(path, { method: method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(data) });

  const showHistory = (messages) => {
    messageList.replaceChildren();
    for (const m of messages) addMessage(m.rola, m.tekst);
  };

  const addNote = (n) => {
    const list = el('notes');
    if (list.querySelector('.muted')) list.replaceChildren();
    if (list.querySelector(`[data-id="${n.id}"]`)) return;
    const li = document.createElement('li');
    li.dataset.id = n.id;
    li.textContent = `${n.autor}: ${n.tekst}`;
    list.append(li);
  };

  const showConsent = (z) => {
    if (document.getElementById(`consent-${z.id}`)) return;
    const card = document.createElement('div');
    card.className = 'consent';
    card.id = `consent-${z.id}`;
    const description = document.createElement('p');
    description.textContent = `Asystent prosi o zgodę: ${z.opis}`;
    const countdown = document.createElement('small');
    let remaining = z.limitSekund || 300;
    const timer = setInterval(() => {
      remaining -= 1;
      countdown.textContent = remaining > 0 ? `Bez decyzji w ciągu ${Math.ceil(remaining / 60)} min zwrot zostanie odrzucony.` : 'Czas minął — zwrot odrzucony.';
      if (remaining <= 0) { clearInterval(timer); card.remove(); }
    }, 1000);
    const decide = async (decision) => {
      clearInterval(timer);
      card.querySelectorAll('button').forEach((b) => (b.disabled = true));
      await sendJson(`/sesje/${sessionId}/zgody/${z.id}`, 'POST', { decyzja: decision }).catch(() => {});
      card.remove();
    };
    const approve = document.createElement('button');
    approve.textContent = 'Zgoda';
    approve.className = 'consent-yes';
    approve.onclick = () => decide('zgoda');
    const deny = document.createElement('button');
    deny.textContent = 'Odmowa';
    deny.className = 'consent-no';
    deny.onclick = () => decide('odmowa');
    card.append(description, approve, deny, countdown);
    el('consents').append(card);
  };

  const connectStream = () => {
    source?.close();
    source = new EventSource(`/sesje/${sessionId}/zdarzenia`);
    const listen = (type, handler) => source.addEventListener(type, (e) => handler(JSON.parse(e.data)));

    listen('delta', (d) => {
      if (!bubble) bubble = addMessage('assistant', '');
      bubble.textContent += d.tekst;
      messageList.scrollTop = messageList.scrollHeight;
    });
    listen('wiadomosc', (d) => {
      if (bubble) bubble.textContent = d.tekst;
      else addMessage('assistant', d.tekst);
      bubble = null;
    });
    listen('narzedzie', (d) => {
      addLogEntry(d.faza === 'start' ? `narzędzie ${d.nazwa}(${d.argumenty ? JSON.stringify(d.argumenty) : ''})` : `narzędzie ${d.nazwa ?? ''} zakończone ${d.sukces ? '✔' : '✘'}`);
      if (d.faza === 'koniec' && d.nazwa === 'create_return') el('consents').replaceChildren();
    });
    listen('zgoda', showConsent);
    listen('tura', () => addLogEntry('start tury'));
    listen('bezczynnosc', () => { bubble = null; addLogEntry('asystent skończył'); });
    listen('blad', (d) => { setStatus(`Błąd runtime: ${d.komunikat}`, true); });
    listen('notatka', (n) => { addNote(n); addLogEntry(`notatka konsultanta: ${n.tekst}`); });
    listen('eskalacja', () => { addLogEntry('eskalacja zgłoszona do konsultanta L2'); setStatus('Zgłoszenie przekazane konsultantowi L2.'); });

    source.onerror = () => {
      if (source.readyState === EventSource.CLOSED || source.readyState === EventSource.CONNECTING) {
        fetch('/zdrowie', { cache: 'no-store' }).then((o) => { if (!o.ok) failOver(); }).catch(failOver);
      }
    };
  };

  const openSession = async (id) => {
    setStatus('Otwieram sesję…');
    const res = await request(`/sesje/${encodeURIComponent(id)}`);
    if (res.status === 401) { setStatus('Zaloguj się ponownie.', true); return false; }
    if (res.status === 403) { setStatus('To nie jest Twoja rozmowa — brak dostępu.', true); localStorage.removeItem(STORAGE_KEY); return false; }
    if (!res.ok) { setStatus(`Nie udało się otworzyć sesji (${res.status}).`, true); return false; }
    const data = await res.json();
    sessionId = data.id;
    localStorage.setItem(STORAGE_KEY, sessionId);
    showHistory(data.historia);
    connectStream();
    setActive(true);
    setStatus(`Sesja ${sessionId} — wznowiona na ${origin}, wiadomości: ${data.liczbaWiadomosci}.`);
    addLogEntry(`sesja otwarta (${data.liczbaWiadomosci} wiadomości w historii)`);

    const notes = await request(`/sesje/${sessionId}/notatki`).then((o) => (o.ok ? o.json() : [])).catch(() => []);
    notes.forEach(addNote);
    const consents = await request(`/sesje/${sessionId}/zgody`).then((o) => (o.ok ? o.json() : [])).catch(() => []);
    consents.forEach(showConsent);
    return true;
  };

  const newSession = async () => {
    const res = await request('/sesje', { method: 'POST' });
    if (res.status === 401) { setStatus('Zaloguj się ponownie.', true); return; }
    if (!res.ok) { setStatus(`Nie udało się utworzyć sesji (${res.status}).`, true); return; }
    const { id } = await res.json();
    messageList.replaceChildren();
    el('notes').replaceChildren();
    await openSession(id);
  };

  el('message-form').addEventListener('submit', async (e) => {
    e.preventDefault();
    const text = input.value.trim();
    if (!text || !sessionId) return;
    input.value = '';
    addMessage('user', text);
    const res = await sendJson(`/sesje/${sessionId}/wiadomosci`, 'POST', { tekst: text }).catch(() => null);
    if (res && !res.ok) setStatus(`Wiadomość nie została przyjęta (${res.status}).`, true);
  });

  el('new-chat').addEventListener('click', newSession);

  escalateButton.addEventListener('click', async () => {
    const reason = prompt('Dlaczego chcesz rozmawiać z konsultantem?', 'Proszę o pomoc konsultanta w sprawie zwrotu');
    if (!reason) return;
    const res = await sendJson(`/sesje/${sessionId}/eskaluj`, 'POST', { powod: reason }).catch(() => null);
    if (res?.ok) setStatus(res.status === 202 ? 'Zgłoszenie przekazane konsultantowi L2.' : 'Zgłoszenie już czeka na konsultanta.');
    else setStatus('Nie udało się zgłosić eskalacji.', true);
  });

  endButton.addEventListener('click', async () => {
    if (!confirm('Zakończyć rozmowę? Historia zostanie usunięta.')) return;
    const res = await request(`/sesje/${sessionId}`, { method: 'DELETE' });
    if (res.ok) {
      source?.close();
      localStorage.removeItem(STORAGE_KEY);
      sessionId = null;
      setActive(false);
      messageList.replaceChildren();
      setStatus('Rozmowa zakończona, dane sesji usunięte.');
    }
  });

  (async () => {
    const fromUrl = new URLSearchParams(location.search).get('sesja');
    const remembered = fromUrl || localStorage.getItem(STORAGE_KEY);
    if (remembered && (await openSession(remembered))) {
      history.replaceState(null, '', '/');
      return;
    }
    await newSession();
  })();
})();
