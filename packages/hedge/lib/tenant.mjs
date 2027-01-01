// The package's defaults for a site's settings. The manifest, Worker and Vite
// all start with these, even before an app has built its server.
export function defaults(pkg) {
  const title = pkg.displayName ?? pkg.name[0].toUpperCase() + pkg.name.slice(1);
  const { slug = pkg.name, logo = '/public/logo.png', features = [] } = pkg.hedge ?? {};
  return {
    BASE_PATH: '', SITE_TITLE: title, ADMIN_TITLE: title + ' Admin',
    SITE_SLUG: slug, SITE_LOGO: logo, SITE_LOCALE: '',
    SITE_FEATURES: features.join(','), SITE_INFO_URL: '', SITE_INFO_LABEL: '',
  };
}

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

// A site mounted under a base path owns nothing at the root: a reader who arrives there is sent
// to the site. (A build made for one base path used to do this with a _redirects file.)
export function home(request, base) {
  const prefix = mount(base);
  if (!prefix || !['GET', 'HEAD'].includes(request.method)) return null;
  if (new URL(request.url).pathname !== '/') return null;
  return new Response(null, { status: 302, headers: { Location: prefix + '/' } });
}

// A site's own stylesheet: a local path to a .css file, or nothing.
export function stylesheet(value) {
  return typeof value === 'string' && /^(?:\/[A-Za-z0-9_.-]+)+\.css$/.test(value) && !value.includes('..') ? value : '';
}

// What a page is handed. The names are a namespace, not a list: every setting a site names SITE_*
// is public and reaches the page. Nothing outside that prefix does, bar what is worked out here
// (the base path, the features, the sign-in mode) and a phone shell's API origin, return address
// and upload route. So a site adds a setting by naming it, and a secret cannot be handed over by
// being left in the environment.
export function bootstrap(env, features, managed) {
  const values = { BASE_PATH: mount(env.BASE_PATH) };
  for (const name of Object.keys(env).filter(name => name.startsWith('SITE_')).sort()) {
    // A setting the package declares with no default is in the environment as ''. A site names
    // a setting by giving it a value, so an empty one is not handed over.
    if (typeof env[name] === 'string' && env[name]) values[name] = env[name];
  }
  values.SITE_FEATURES = features.join(',');
  values.HEDGE_MANAGED_SIGN_IN = managed;
  if (managed && env.SAASAAS_ADMISSION) values.HEDGE_ADMISSION = env.SAASAAS_ADMISSION;
  // Only a shell bundled into a phone app names the API's origin; a browser's is the page's own.
  // Such a shell also names the address its sign-in comes back to (MOBILE_RETURN_URL, the custom
  // scheme the app registered), which lib/guest-session.js waits for.
  if (typeof env.API_ORIGIN === 'string' && env.API_ORIGIN) {
    values.API_ORIGIN = env.API_ORIGIN.replace(/\/$/, '');
    if (typeof env.MOBILE_RETURN_URL === 'string' && env.MOBILE_RETURN_URL) values.HEDGE_MOBILE_RETURN_URL = env.MOBILE_RETURN_URL;
    // And the route its guests' uploads go to, with the bearer (MOBILE_UPLOAD_PATH: the app's own
    // route on that origin; the framework's guest upload reads only a cookie). A local path or nothing.
    if (typeof env.MOBILE_UPLOAD_PATH === 'string' && /^(?:\/[A-Za-z0-9_-]+)+$/.test(env.MOBILE_UPLOAD_PATH)) {
      values.HEDGE_MOBILE_UPLOAD_PATH = env.MOBILE_UPLOAD_PATH;
    }
  }
  // JSON quoting protects the JS string. Escape every '<' for the HTML script tokenizer.
  const script = Object.entries(values).map(([key, value]) =>
    'window.' + key + '=' + JSON.stringify(value).replaceAll('<', '\\u003c') + ';').join('');
  return '<script>' + script + '</script>';
}

// Workers HTMLRewriter callbacks share the script encoder with Vite.
//
// `kind` says whose page this is. The framework has two shells, and it dresses those: 'site'
// (index.html) gets the site's title, its class on the body and its stylesheet after the shared
// ones; 'admin' gets the admin title. Any other HTML file is a 'page' of the app's own (a mounted
// view, say): it is handed the settings and has its addresses put under the base path, and its
// title and styling are left as the app wrote them.
export function render(response, env, features, managed, kind) {
  const admin = kind === 'admin';
  const site = kind === 'site';
  const prefix = mount(env.BASE_PATH);
  const sheet = site ? stylesheet(env.SITE_STYLESHEET) : '';
  const rewrite = new HTMLRewriter()
    .on('head', { element(el) {
      el.prepend(bootstrap(env, features, managed), { html: true });
      if (sheet) el.append('<link rel="stylesheet" href="' + prefix + sheet + '">', { html: true });
    } });
  if (admin || site) {
    const title = admin ? env.ADMIN_TITLE : env.SITE_TITLE;
    rewrite.on('title', { element(el) { el.setInnerContent(title); } });
  }
  if (managed) rewrite.on('script[data-hedge-owner-key]', { element(el) { el.remove(); } });
  if (site && env.SITE_SLUG) {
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
