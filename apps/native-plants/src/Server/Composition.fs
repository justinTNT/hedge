module Server.Composition

// This app's own routes, bound once. Each field of the generated Server.RouteContract.Handlers
// is the handler that answers that endpoint, closed over this Worker's Env; the Worker hands
// the record to Server.Routes.dispatch. An endpoint added to Models/Api.fs needs its line
// here: until it has one, this file does not compile.

open Server.Env

let bind (env: Env) : Server.RouteContract.Handlers =
    { identifyNote = Server.Handlers.identifyNote env
      saveFieldNote = Server.Handlers.saveFieldNote env
      promotePhoto = Server.Handlers.promotePhoto env
      reviewCorrection = Server.Handlers.reviewCorrection env
      selectHero = Server.Handlers.selectHero env
      deletePhoto = Server.Handlers.deletePhoto env
      updatePhoto = Server.Handlers.updatePhoto env
      deleteNote = Server.Handlers.deleteNote env
      saveNote = Server.Handlers.saveNote env
      getReview = fun query request ctx -> Server.Handlers.getReview query request env ctx
      getPersonal = fun id request ctx -> Server.Handlers.getPersonal id request env ctx
      getAccess = fun () request ctx -> Server.Handlers.getAccess request env ctx
      searchPlants = fun query -> Server.Handlers.searchPlants query env
      getRevision = fun () -> Server.Handlers.getRevision env
      getAccounts = fun () -> Server.Handlers.getAccounts env
      getPlant = fun id -> Server.Handlers.getPlant id env
      getCatalogue = fun () -> Server.Handlers.getCatalogue env }
