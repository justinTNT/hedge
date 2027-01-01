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
      Bearer = None
      // Site-selected (AttributionPolicy: justat = articles + blog comments, ndct = articles only).
      CommentTables = Server.AttributionPolicy.commentTables
      ReassignStatements = Server.AttributionPolicy.reassignStatements
      // No page here that the claim screen cannot serve: every sign-in returns through it.
      ActivateOnReturn = fun _ -> false }
