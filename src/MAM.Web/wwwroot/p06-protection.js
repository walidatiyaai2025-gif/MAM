(() => {
  pages.protection = ['Backup Protection', 'حماية النسخة الاحتياطية'];
  const navHost = document.getElementById('nav');
  const protectionButton = document.createElement('button');
  protectionButton.dataset.route = 'protection';
  protectionButton.textContent = pages.protection[0];
  const adminButton = navHost.querySelector('[data-route="admin"]');
  navHost.insertBefore(protectionButton, adminButton || null);
  protectionButton.addEventListener('click', () => { route = 'protection'; render(); });

  const baseRender = render;
  render = function () {
    baseRender();
    protectionButton.classList.toggle('active', route === 'protection');
    protectionButton.textContent = pages.protection[arabic ? 1 : 0];
    if (route === 'protection') void loadProtectionAdmin();
  };

  async function request(path, options) {
    const response = await fetch(path, { headers: { Accept: 'application/json' }, ...options });
    if (response.status === 401 || response.status === 403) throw Object.assign(new Error('denied'), { kind: 'denied' });
    if (response.status === 503) throw Object.assign(new Error('degraded'), { kind: 'degraded' });
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    return response.status === 204 ? null : response.json();
  }

  function protectionState(kind, heading, detail) {
    return `<div class="state ${kind}"><strong>${esc(heading)}</strong><br>${esc(detail)}</div>`;
  }

  async function loadProtectionAdmin() {
    const languageAtRequest = arabic;
    content.innerHTML = `${lead(arabic ? 'حماية النسخة الاحتياطية' : 'Backup Protection', arabic ? 'حالة الحماية الفعلية من الخدمة المركزية.' : 'Authoritative protection state from the Central API.', 'P06 · CENTRAL API')}<div class="card">${protectionState('loading', 'Loading', arabic ? 'جاري تحميل حالة النسخة الاحتياطية…' : 'Loading Backup Storage health and protection counts…')}</div>`;
    try {
      const [summary, health] = await Promise.all([
        request('/client-api/protection/summary'),
        request('/client-api/protection/health')
      ]);
      if (route !== 'protection' || languageAtRequest !== arabic) return;
      const healthState = health.isReady
        ? protectionState('empty', arabic ? 'جاهز' : 'Ready', arabic ? 'Primary و Backup جاهزان للتحقق.' : 'Primary and Backup targets are ready for verified protection.')
        : protectionState('degraded', 'Degraded', health.detail || 'Backup Storage is unavailable; no asset is promoted to Protected.');
      content.innerHTML = `${lead(arabic ? 'حماية النسخة الاحتياطية' : 'Backup Protection', arabic ? 'Protected لا تظهر إلا بعد تطابق SHA-256 والحجم.' : 'Protected is shown only after independent SHA-256 and length verification.', 'P06 · LIVE')}
        <div class="grid four"><div class="card metric"><strong>${summary.protected ?? 0}</strong><span>Protected</span><small>Primary + Backup verified</small></div><div class="card metric"><strong>${summary.pending ?? 0}</strong><span>Backup Pending</span><small>Awaiting verified copy</small></div><div class="card metric"><strong>${summary.failed ?? 0}</strong><span>Backup Failed</span><small>Primary preserved</small></div><div class="card metric"><strong>${summary.mismatch ?? 0}</strong><span>Mismatch</span><small>Never silently accepted</small></div></div>
        <div class="card"><h3>${arabic ? 'صحة التخزين' : 'Storage health'}</h3>${healthState}<p><strong>Primary:</strong> ${esc(health.primaryTargetId)}<br><strong>Backup:</strong> ${esc(health.backupTargetId)}</p></div>
        <div class="card"><h3>${arabic ? 'عمليات الحماية' : 'Protection actions'}</h3><div class="toolbar"><button id="p06Queue" class="action">${arabic ? 'إضافة النسخ المعلقة' : 'Queue pending copies'}</button><button id="p06Recheck" class="action">${arabic ? 'إعادة فحص السلامة' : 'Queue integrity recheck'}</button></div><div id="p06ActionState" aria-live="polite"></div></div>
        <div class="card"><h3>${arabic ? 'حماية أصل محدد' : 'Asset protection lookup'}</h3><div class="toolbar"><input id="p06AssetId" placeholder="${arabic ? 'معرّف الأصل GUID' : 'Asset GUID'}" aria-label="${arabic ? 'معرّف الأصل' : 'Asset ID'}"/><button id="p06Lookup" class="action">${arabic ? 'عرض حماية الأصل' : 'View asset protection'}</button></div><div id="p06AssetState" aria-live="polite"></div></div>`;
      const reconciliation = document.createElement('section');
      reconciliation.className = 'card';
      reconciliation.innerHTML = `<h3>${arabic ? 'مطابقة التخزين واستعادة الأصول' : 'Storage reconciliation and recovery'}</h3>
        <p>${arabic ? 'فحص للقراءة فقط، والاستعادة من نسخة احتياطية سليمة بعد التأكيد.' : 'Read-only verification; restore from a verified backup only after confirmation.'}</p>
        <div class="toolbar"><button class="action" id="p06Scan">${arabic ? 'بدء الفحص' : 'Start scan'}</button><button class="action" id="p06Next" disabled>${arabic ? 'الدفعة التالية' : 'Next batch'}</button></div>
        <div id="p06ReconResults" aria-live="polite"></div>`;
      content.appendChild(reconciliation);
      bindReconciliation(reconciliation);
      bindAdminActions();
    } catch (error) {
      if (route !== 'protection' || languageAtRequest !== arabic) return;
      const kind = error.kind === 'denied' ? 'denied' : error.kind === 'degraded' ? 'degraded' : 'error';
      const heading = error.kind === 'denied' ? 'Permission denied' : error.kind === 'degraded' ? 'Degraded' : 'API error';
      const detail = error.kind === 'denied'
        ? (arabic ? 'لا توجد صلاحية لعرض أو تشغيل إدارة الحماية.' : 'The current identity cannot administer backup protection.')
        : error.kind === 'degraded'
          ? (arabic ? 'خدمة الحماية غير جاهزة، ولن يتم إعلان أي أصل Protected.' : 'Protection is degraded; assets remain non-Protected.')
          : (arabic ? 'تعذر الوصول إلى خدمة الحماية المركزية.' : 'The Central API protection service is unreachable.');
      content.innerHTML = `${lead(arabic ? 'حماية النسخة الاحتياطية' : 'Backup Protection', detail, 'P06 · CENTRAL API')}<div class="card">${protectionState(kind, heading, detail)}</div>`;
    }
  }

  function bindReconciliation(panel) {
    const scan = panel.querySelector('#p06Scan');
    const next = panel.querySelector('#p06Next');
    const host = panel.querySelector('#p06ReconResults');
    let cursor = null, busy = false, hasNext = false;
    const labels = { verified:'سليم', missing:'مفقود', target_mismatch:'هوية تخزين مختلفة', checksum_or_length_mismatch:'اختلاف البصمة أو الحجم', unreadable:'تعذر القراءة', not_registered:'غير مسجل' };
    const label = value => arabic ? (labels[value] || value) : value;
    async function load(reset) {
      if (busy) return;
      busy = true; scan.disabled = next.disabled = true;
      if (reset) cursor = null;
      host.textContent = arabic ? 'جاري التحقق من الملفات…' : 'Verifying files…';
      try {
        const rows = await request('/client-api/protection/reconciliation?limit=20' + (cursor ? '&after=' + encodeURIComponent(cursor) : ''));
        if (!panel.isConnected) return;
        host.replaceChildren();
        hasNext = rows.length === 20;
        if (rows.length) cursor = rows[rows.length-1].assetId;
        if (!rows.length) host.textContent = arabic ? 'لا توجد ملفات أخرى.' : 'No more files.';
        for (const row of rows) {
          const line = document.createElement('div');
          line.className = 'toolbar';
          const info = document.createElement('span');
          info.textContent = row.assetId + ' · Primary: ' + label(row.primaryStatus) + ' · Backup: ' + label(row.backupStatus);
          line.appendChild(info);
          if (row.verifiedBackupRecoveryCandidate) {
            const restore = document.createElement('button');
            restore.className = 'action';
            restore.textContent = arabic ? 'استعادة الأصل' : 'Restore original';
            restore.addEventListener('click', async () => {
              if (busy || !window.confirm(arabic ? 'استعادة الأصل المفقود من النسخة الاحتياطية السليمة؟' : 'Restore the missing original from the verified backup?')) return;
              busy = true; scan.disabled = next.disabled = restore.disabled = true;
              try {
                await request('/client-api/protection/reconciliation/' + encodeURIComponent(row.assetId) + '/restore', {method:'POST'});
                info.textContent += arabic ? ' · تمت الاستعادة' : ' · Restored';
              } catch (error) {
                info.textContent += arabic ? ' · لم تتم الاستعادة، أعد الفحص' : ' · Restore not confirmed; scan again';
              } finally { busy = false; scan.disabled = false; next.disabled = !hasNext; }
            });
            line.appendChild(restore);
          }
          host.appendChild(line);
        }
      } catch (error) {
        hasNext = false;
        host.textContent = arabic ? 'تعذر الفحص أو لا توجد صلاحية.' : 'Scan failed or permission denied.';
      } finally { busy = false; scan.disabled = false; next.disabled = !hasNext; }
    }
    scan.addEventListener('click', () => void load(true));
    next.addEventListener('click', () => void load(false));
  }

  function bindAdminActions() {
    const stateBox = document.getElementById('p06ActionState');
    document.getElementById('p06Queue')?.addEventListener('click', async () => {
      stateBox.innerHTML = protectionState('loading', 'Loading', arabic ? 'جاري إضافة النسخ المعلقة…' : 'Queueing eligible verified Primary originals…');
      try {
        const result = await request('/client-api/protection/queue', { method: 'POST' });
        stateBox.innerHTML = protectionState('empty', arabic ? 'تمت الإضافة' : 'Queued', arabic ? `تمت إضافة ${result.queued ?? 0} مهمة حماية.` : `${result.queued ?? 0} protection item(s) queued.`);
      } catch (error) {
        stateBox.innerHTML = protectionState(error.kind === 'denied' ? 'denied' : 'error', error.kind === 'denied' ? 'Permission denied' : 'API error', arabic ? 'لم تقبل الخدمة المركزية العملية.' : 'The operation was not accepted by the Central API.');
      }
    });
    document.getElementById('p06Recheck')?.addEventListener('click', async () => {
      stateBox.innerHTML = protectionState('loading', 'Loading', arabic ? 'جاري إضافة فحوصات السلامة…' : 'Queueing integrity rechecks for protected assets…');
      try {
        const result = await request('/client-api/protection/integrity/recheck?olderThanHours=24', { method: 'POST' });
        stateBox.innerHTML = protectionState('empty', arabic ? 'تمت الإضافة' : 'Queued', arabic ? `تمت إضافة ${result.queued ?? 0} عملية إعادة فحص.` : `${result.queued ?? 0} integrity recheck(s) queued.`);
      } catch (error) {
        stateBox.innerHTML = protectionState(error.kind === 'denied' ? 'denied' : 'error', error.kind === 'denied' ? 'Permission denied' : 'API error', arabic ? 'لم تقبل الخدمة المركزية العملية.' : 'The operation was not accepted by the Central API.');
      }
    });
    document.getElementById('p06Lookup')?.addEventListener('click', async () => {
      const host = document.getElementById('p06AssetState');
      const raw = document.getElementById('p06AssetId')?.value.trim() || '';
      if (!/^[0-9a-f-]{36}$/i.test(raw)) {
        host.innerHTML = protectionState('error', arabic ? 'تحقق من البيانات' : 'Validation', arabic ? 'أدخل معرّف أصل صحيحًا.' : 'Enter a valid asset GUID.');
        return;
      }
      host.innerHTML = protectionState('loading', 'Loading', arabic ? 'جاري تحميل حالة الحماية…' : 'Loading asset protection…');
      try {
        const record = await request(`/client-api/protection/assets/${encodeURIComponent(raw)}`);
        host.innerHTML = protectionState('empty', String(record.state), `${arabic ? 'التخزين الأساسي' : 'Primary'}: ${record.primaryTargetId} · ${arabic ? 'التخزين الاحتياطي' : 'Backup'}: ${record.backupTargetId} · SHA-256 ${record.expectedSha256}`);
      } catch (error) {
        host.innerHTML = protectionState(error.kind === 'denied' ? 'denied' : 'error', error.kind === 'denied' ? 'Permission denied' : 'API error', arabic ? 'تعذر تحميل حالة الحماية.' : 'Asset protection could not be loaded.');
      }
    });
  }
})();
