module Server.Composition

// This app's own routes, bound once. Each field of the generated Server.RouteContract.Handlers
// is the handler that answers that endpoint, closed over this Worker's Env; the Worker hands
// the record to Server.Routes.dispatch. An endpoint added to Models/Api.fs needs its line
// here: until it has one, this file does not compile.

open Server.Env

let bind (env: Env) : Server.RouteContract.Handlers =
    { search = fun id -> Server.Handlers.search id env
      getArticle = fun id -> Server.Handlers.getArticle id env
      getSection = fun id -> Server.Handlers.getSection id env
      getFront = fun () -> Server.Handlers.getFront env }
