import { hasFeature } from './dist/client/packages/hedge/src/Hedge/Tenant.js';

if (hasFeature('catalogueDownload')) {
  const panel = document.getElementById('catalogue');
  const status = panel.querySelector('[role=status]');
  panel.hidden = false;
  panel.querySelector('button').onclick = async () => {
    status.textContent = '';
    try {
      const headers = window.HEDGE_MANAGED_SIGN_IN ? {} : { 'X-Admin-Key': localStorage.getItem('adminKey') || '' };
      const response = await fetch(window.BASE_PATH + '/api/catalogue', { headers, cache: 'no-store', redirect: 'error' });
      if (!response.ok) {
        status.textContent = 'Sign in as the owner and check that catalogue downloads are enabled.';
        return;
      }
      const link = document.createElement('a');
      link.href = URL.createObjectURL(await response.blob());
      link.download = 'catalogue.json';
      link.click();
      setTimeout(() => URL.revokeObjectURL(link.href), 1000);
    } catch {
      status.textContent = 'Could not download the catalogue. Please try again.';
    }
  };
}
