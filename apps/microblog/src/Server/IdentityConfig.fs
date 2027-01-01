module Server.IdentityConfig

// This site's identity, as the identity module asks for it (Identity.Services): the one value the
// Worker, the content modules' Services and the identity routes are bound from. What the deployment
// sets for guest signing is read off the env under the framework's own names
// (Hedge.GuestSession.fromEnv).

open Server.Env

let identity (env: Env) : Identity.Services.Services =
    { DB = env.DB
      Guests = Hedge.GuestSession.fromEnv env
      // The native app's bearer stands for its guest on a write (a comment, an identity change); a web
      // request carries none and is judged by its cookie alone.
      Bearer = Some (Identity.Mobile.bearer env.DB) }
