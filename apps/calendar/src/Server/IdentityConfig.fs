module Server.IdentityConfig

// This site's identity, as the identity module asks for it (Identity.Services): the one value the
// Worker's sign-in and guest session, the content modules' guest checks and the identity routes are
// all bound from. What the deployment sets (guest signing, sign-in providers, email) is read off the
// env under the framework's own names (Hedge.GuestSession.fromEnv, Hedge.Router.signInFromEnv); a
// site that keeps its settings otherwise fills those two records itself. What the site decides is
// said here.

open Server.Env

let identity (env: Env) : Identity.Services.Services =
    let guests = Hedge.GuestSession.fromEnv env
    { DB = env.DB
      // A managed instance is reached through the platform's router, which keeps the visitor's scheme
      // (notes/PLATFORM.md): its cookie is Secure when the request is. Standing alone, ENVIRONMENT decides.
      Guests = if env.Instance.Managed then { guests with Secure = Hedge.Router.isHttps } else guests
      SignIn = Hedge.Router.signInFromEnv env
      Bearer = None
      CommentTables = Server.AttributionPolicy.commentTables
      ReassignStatements = Server.AttributionPolicy.reassignStatements
      // No page here that the claim screen cannot serve: every sign-in returns through it.
      ActivateOnReturn = fun _ -> false }
