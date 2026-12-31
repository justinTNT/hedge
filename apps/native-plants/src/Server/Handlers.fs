module Server.Handlers
open Fable.Core
open Thoth.Json
open Hedge.Codec
open Hedge.Workers
open Hedge.Router
open Models.Api
open Server.Env

let inline private respond value = okJson (encode value |> Encode.toString 0)
let getCatalogue (env: Env) = promise {
    let! catalogue = CatalogueStore.get env
    return respond catalogue.Public
}
let getPlant (id: string) (env: Env) = promise {
    let! catalogue = CatalogueStore.get env
    match Map.tryFind id catalogue.ById with
    | Some plant -> return respond ({Plant=plant}: GetPlant.Response)
    | None -> return notFound ()
}
let searchPlants (query: SearchPlants.Query) (env: Env) = promise {
    let! catalogue = CatalogueStore.get env
    let plants = NativePlants.Catalogue.filter query catalogue.Public.Plants
    return respond ({Plants=plants;Total=plants.Length}: SearchPlants.Response)
}
let getAccounts (env: Env) = promise {
    let! catalogue = CatalogueStore.get env
    let plants = catalogue.ById |> Map.toList |> List.map snd |> List.sortBy (fun d -> NativePlants.Catalogue.normalize d.Card.ScientificName, d.Card.Id)
    return respond ({Plants=plants; Revision=catalogue.Public.Revision}: GetAccounts.Response)
}
let getRevision (env: Env) = promise {
    let! catalogue = CatalogueStore.get env
    return respond ({Revision=catalogue.Public.Revision}:GetRevision.Response)
}

// Generated request-aware handlers keep contribution policy in this app.
let inline private privateResponse cookie value = ContributionApi.decorate cookie (respond value)
let getAccess request (env:Env) _ctx = promise {
    let! allowed,cookie=Contributions.reviewer env request
    let! identify,renewal=Contributions.identifier env request
    return privateResponse (Option.orElse cookie renewal) ({CanEditCatalogue=AuthConfig.isOwner env request;CanReview=allowed;CanIdentify=identify}:GetAccess.Response)
}
let getPersonal id request (env:Env) _ctx =
    ContributionApi.withOwner request env id (fun who -> promise {
        let! data=Contributions.personalData env id who
        return privateResponse who.Cookie ({Personal=ContributionApi.personalSnapshot data}:GetPersonal.Response)
    })
let getReview (query:GetReview.Query) request (env:Env) _ctx =
    ContributionApi.withReviewAccess request env (fun cookie curate identify -> promise {
        let! data=Contributions.reviewDataFor env (match System.Int32.TryParse(Option.defaultValue "0" query.Page) with true,n -> n | _ -> 0) curate identify
        return privateResponse cookie ({Review=ContributionApi.reviewSnapshot data}:GetReview.Response)
    })

let private saveNoteOf (who:Contributions.Owner) (body: SaveNote.Request) request (env:Env) =
    ContributionApi.forOwner request env body.PlantId who (fun who ->
        Contributions.mutateCommand env body.PlantId who (Models.Contributions.SaveNote(body.Id,body.Revision,body.Text,body.Correction))
            (fun data -> privateResponse who.Cookie ({Personal=ContributionApi.personalSnapshot data}:SaveNote.Response)))

let private deleteNoteOf (who:Contributions.Owner) (body: DeleteNote.Request) request (env:Env) =
    ContributionApi.forOwner request env body.PlantId who (fun who ->
        Contributions.mutateCommand env body.PlantId who (Models.Contributions.DeleteNote(body.Id,body.Revision))
            (fun data -> privateResponse who.Cookie ({Personal=ContributionApi.personalSnapshot data}:DeleteNote.Response)))

let private updatePhotoOf (who:Contributions.Owner) (body: UpdatePhoto.Request) request (env:Env) =
    ContributionApi.forOwner request env body.PlantId who (fun who ->
        Contributions.mutateCommand env body.PlantId who (Models.Contributions.UpdatePhoto(body.Id,body.Revision,body.Caption,body.Photographer,body.Offered))
            (fun data -> privateResponse who.Cookie ({Personal=ContributionApi.personalSnapshot data}:UpdatePhoto.Response)))

let private deletePhotoOf (who:Contributions.Owner) (body: DeletePhoto.Request) request (env:Env) =
    ContributionApi.forOwner request env body.PlantId who (fun who ->
        Contributions.mutateCommand env body.PlantId who (Models.Contributions.DeletePhoto(body.Id,body.Revision))
            (fun data -> privateResponse who.Cookie ({Personal=ContributionApi.personalSnapshot data}:DeletePhoto.Response)))

let private selectHeroOf (who:Contributions.Owner) (body: SelectHero.Request) request (env:Env) =
    ContributionApi.forOwner request env body.PlantId who (fun who ->
        Contributions.mutateCommand env body.PlantId who (Models.Contributions.SelectHero body.Id)
            (fun data -> privateResponse who.Cookie ({Personal=ContributionApi.personalSnapshot data}:SelectHero.Response)))

let private reviewCorrectionOf cookie (body: ReviewCorrection.Request) request (env:Env) ctx =
    ContributionApi.reviewing cookie (fun cookie -> promise {
        let! changed=Contributions.applyCuratorCommand env (Models.Contributions.CorrectionRead(body.Id,body.Revision,body.Read))
        if changed then return! getReview {Page=Some(string body.Page)} request env ctx
        else return Contributions.conflict cookie
    })

let private promotePhotoOf cookie (body: PromotePhoto.Request) request (env:Env) ctx =
    ContributionApi.reviewing cookie (fun cookie -> promise {
        let! changed=Contributions.applyCuratorCommand env (Models.Contributions.PromotePhoto(body.Id,body.Revision))
        if changed then return! getReview {Page=Some(string body.Page)} request env ctx
        else return Contributions.conflict cookie
    })

let private saveFieldNoteOf (who:Contributions.Owner) (body: SaveFieldNote.Request) request (env:Env) =
    ContributionApi.forOwner request env body.PlantId who (fun who ->
        Contributions.mutateCommand env body.PlantId who (Models.Contributions.SaveEntry(body.Id,body.Revision,body.Text,body.Purpose,body.PhotoIds))
            (fun data -> privateResponse who.Cookie ({Personal=ContributionApi.personalSnapshot data}:SaveFieldNote.Response)))

let private identifyNoteOf cookie (body: IdentifyNote.Request) request (env:Env) ctx =
    ContributionApi.reviewing cookie (fun cookie -> promise {
        let! changed=FieldNotes.identify env request body
        if changed then return! getReview {Page=Some(string body.Page)} request env ctx
        else return Contributions.conflict cookie
    })

// Each v2 write as the generated routes take it: bound from `env` with who may send it and how
// much (the rules and the limit are ContributionApi's). The rule is asked before any of the body is
// read, and the handler is handed whom it admitted: the notebook's owner, or a reviewer's or
// identifier's renewed session.
let private own (env:Env) handle =
    Hedge.Access.bind (ContributionApi.ownerRule env) ContributionApi.commandBytes (fun who body request _ctx -> handle who body request env)
let private review (env:Env) handle =
    Hedge.Access.bind (ContributionApi.reviewerRule env) ContributionApi.commandBytes (fun cookie body request ctx -> handle cookie body request env ctx)
let private identify (env:Env) handle =
    Hedge.Access.bind (ContributionApi.identifierRule env) ContributionApi.commandBytes (fun cookie body request ctx -> handle cookie body request env ctx)
let saveNote (env: Env) : Hedge.Access.Bound<SaveNote.Request> = own env saveNoteOf
let deleteNote (env: Env) : Hedge.Access.Bound<DeleteNote.Request> = own env deleteNoteOf
let updatePhoto (env: Env) : Hedge.Access.Bound<UpdatePhoto.Request> = own env updatePhotoOf
let deletePhoto (env: Env) : Hedge.Access.Bound<DeletePhoto.Request> = own env deletePhotoOf
let selectHero (env: Env) : Hedge.Access.Bound<SelectHero.Request> = own env selectHeroOf
let saveFieldNote (env: Env) : Hedge.Access.Bound<SaveFieldNote.Request> = own env saveFieldNoteOf
let reviewCorrection (env: Env) : Hedge.Access.Bound<ReviewCorrection.Request> = review env reviewCorrectionOf
let promotePhoto (env: Env) : Hedge.Access.Bound<PromotePhoto.Request> = review env promotePhotoOf
let identifyNote (env: Env) : Hedge.Access.Bound<IdentifyNote.Request> = identify env identifyNoteOf
