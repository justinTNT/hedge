// Only these public settings cross into HTML. The manifest, Worker and Vite
// all start with this same list, even before an app has built its server.
export function defaults(pkg) {
  const title = pkg.displayName ?? pkg.name[0].toUpperCase() + pkg.name.slice(1);
  const { slug = pkg.name, logo = '/public/logo.png', features = [] } = pkg.hedge ?? {};
  return {
    BASE_PATH: '', SITE_TITLE: title, ADMIN_TITLE: title + ' Admin',
    SITE_SLUG: slug, SITE_LOGO: logo, SITE_LOCALE: '',
    SITE_FEATURES: features.join(','), SITE_INFO_URL: '', SITE_INFO_LABEL: '',
  };
}

const settings = Object.keys(defaults({ name: 'hedge' }));

export function siteFeatures(env) {
  return (env.SITE_FEATURES ?? '').split(',').map(name => name.trim()).filter(Boolean);
}

// Only allow local, unambiguous mount points in asset and API URLs.
export function mount(value) {
  return /^(?:\/[A-Za-z0-9_-]+)*\/?$/.test(value) ? value.replace(/\/$/, '') : '';
}

export function atRoot(request, base) {
  const url = new URL(request.url);
  const prefix = mount(base);
  if (prefix && (url.pathname === prefix || url.pathname.startsWith(prefix + '/'))) {
    url.pathname = url.pathname.slice(prefix.length) || '/';
  }
  return new Request(url, request);
}

export function bootstrap(env, features, managed) {
  const values = Object.fromEntries(settings.map(name => [name, env[name]]));
  values.BASE_PATH = mount(env.BASE_PATH);
  values.SITE_FEATURES = features.join(',');
  values.HEDGE_MANAGED_SIGN_IN = managed;
  if (managed && env.SAASAAS_ADMISSION) values.HEDGE_ADMISSION = env.SAASAAS_ADMISSION;
  // JSON quoting protects the JS string. Escape every '<' for the HTML script tokenizer.
  const script = Object.entries(values).map(([key, value]) =>
    'window.' + key + '=' + JSON.stringify(value).replaceAll('<', '\\u003c') + ';').join('');
  return '<script>' + script + '</script>';
}

// Workers HTMLRewriter callbacks share the script encoder with Vite.
export function render(response, env, features, managed, admin) {
  const title = admin ? env.ADMIN_TITLE : env.SITE_TITLE;
  const prefix = mount(env.BASE_PATH);
  const rewrite = new HTMLRewriter()
    .on('head', { element(el) { el.prepend(bootstrap(env, features, managed), { html: true }); } })
    .on('title', { element(el) { el.setInnerContent(title); } });
  if (managed) rewrite.on('script[data-hedge-owner-key]', { element(el) { el.remove(); } });
  if (!admin && env.SITE_SLUG) {
    rewrite.on('body', { element(el) {
      const classes = [el.getAttribute('class'), 'tenant-' + env.SITE_SLUG].filter(Boolean);
      el.setAttribute('class', classes.join(' ').replaceAll('&', '&amp;'));
    } });
  }
  if (prefix) {
    for (const [tag, attr] of [['script', 'src'], ['link', 'href']]) {
      rewrite.on(tag + '[' + attr + ']', { element(el) {
        const path = el.getAttribute(attr);
        if (/^\/(?!\/)/.test(path)) el.setAttribute(attr, prefix + path);
      } });
    }
  }
  const page = rewrite.transform(response);
  for (const key of ['etag', 'last-modified', 'content-length']) page.headers.delete(key);
  page.headers.set('Content-Type', 'text/html; charset=utf-8');
  page.headers.set('Cache-Control', 'private, no-store');
  return page;
}
