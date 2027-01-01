module Server.IdentityConfig

// This site's identity, as the identity module asks for it (Identity.Services): the one value the
// Worker, the content modules' Services and the identity routes are bound from. What the deployment
// sets for guest signing is read off the env under the framework's own names
// (Hedge.GuestSession.fromEnv).

open Server.Env

let identity (env: Env) : Identity.Services.Services =
    let guests = Hedge.GuestSession.fromEnv env
    { DB = env.DB
      // A managed instance is reached through the platform's router, which keeps the visitor's scheme
      // (notes/PLATFORM.md): its cookie is Secure when the request is. Standing alone, ENVIRONMENT decides.
      Guests = if env.Instance.Managed then { guests with Secure = Hedge.Router.isHttps } else guests
      Bearer = None }
