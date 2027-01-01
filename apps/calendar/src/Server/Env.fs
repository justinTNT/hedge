module Server.Env

open Hedge.Workers

type Env = {
    Caller: Hedge.Platform.Caller option
    Instance: Hedge.Platform.Instance<PlatformConfig.Plan, PlatformConfig.Capability>
    DB: D1Database
    EVENTS: DurableObjectNamespace
    BLOBS: R2Bucket
    ADMIN_KEY: string
    // What the deployment sets for guest signing (GUEST_* and ENVIRONMENT), for sign-in (OAUTH_SECRET and
    // each provider's <NAME>_CLIENT_ID and <NAME>_CLIENT_SECRET) and for email (EMAIL_PROVIDER,
    // EMAIL_FROM and the chosen sender's own) is not declared here. The framework reads those itself,
    // under the names it documents (Hedge.GuestSession.fromEnv, Hedge.Router.signInFromEnv,
    // Hedge.Email.senderFromEnv), and Server.IdentityConfig hands them to the identity module.
}
