module Server.IdentityConfig

// This site's identity, as the identity module asks for it (Identity.Services): the one value the
// Worker's sign-in and guest session, the content modules' guest checks and the identity routes are
// all bound from. What the deployment sets (guest signing, sign-in providers, email) is read off the
// env under the framework's own names (Hedge.GuestSession.fromEnv, Hedge.Router.signInFromEnv); a
// site that keeps its settings otherwise fills those two records itself. What the site decides is
// said here.

open Server.Env

let identity (env: Env) : Identity.Services.Services =
    { DB = env.DB
      Guests = Hedge.GuestSession.fromEnv env
      SignIn = Hedge.Router.signInFromEnv env
      // The native app's bearer stands for its guest on a write (a comment, an identity change); a web
      // request carries none and is judged by its cookie alone. The idealist build judges its comments
      // by the cookie alone whatever is said here (Server.ModuleServices, idealist variant).
      Bearer = Some (Identity.Mobile.bearer env.DB)
      CommentTables = Server.AttributionPolicy.commentTables
      ReassignStatements = Server.AttributionPolicy.reassignStatements
      // Two returns skip the claim screen and activate the account at once: the standalone /curator
      // page, which the blog's switcher cannot render, and the native app's sign-in handoff
      // (/api/mobile/return?challenge=…, a path of this site's own).
      ActivateOnReturn = fun returnTo ->
        (returnTo.TrimEnd('/')).EndsWith("/curator") || returnTo.StartsWith("/api/mobile/return") }
