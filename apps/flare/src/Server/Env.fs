module Server.Env

open Hedge.Workers

type Env = {
    DB: D1Database
    EVENTS: DurableObjectNamespace
    BLOBS: R2Bucket
    ADMIN_KEY: string
    /// The flarecam2 Worker whose /api/log is projected into the calendar (Server.Flare): a service binding.
    FLARECAM: ServiceBinding
    /// Public base URL of the camera pictures; a period's first frame is shown from here.
    FLARECAM_PICTURES: string
    OAUTH_SECRET: string
    // Guest signing (GUEST_SECRET, GUEST_KEY_ID, GUEST_KEYRING, GUEST_MIGRATION_START, GUEST_BRIDGE_UNTIL)
    // and ENVIRONMENT are not here: the framework reads them itself, under those names, and says what
    // each is (Hedge.GuestSession.fromEnv).
    GITHUB_CLIENT_ID: string
    GITHUB_CLIENT_SECRET: string
    // OIDC providers (empty ⇒ hidden from /api/auth/providers rather than erroring).
    GOOGLE_CLIENT_ID: string
    GOOGLE_CLIENT_SECRET: string
    MICROSOFT_CLIENT_ID: string
    MICROSOFT_CLIENT_SECRET: string
    LINKEDIN_CLIENT_ID: string
    LINKEDIN_CLIENT_SECRET: string
    // Email magic-link: EMAIL_PROVIDER (resend|mailgun|ses|stub); empty ⇒ off.
    EMAIL_PROVIDER: string
    EMAIL_FROM: string
    RESEND_API_KEY: string
    MAILGUN_API_KEY: string
    MAILGUN_DOMAIN: string
    AWS_SES_ACCESS_KEY_ID: string
    AWS_SES_SECRET_ACCESS_KEY: string
    AWS_SES_REGION: string
}
