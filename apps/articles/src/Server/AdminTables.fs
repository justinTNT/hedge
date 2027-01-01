module Server.AdminTables

// Default composition (justat): the common resources, then the blog's. Selected by HEDGE_SITE in
// Server.fsproj (this file for the default, AdminTables.ndct.fs for ndct, which composes no blog).

let tables =
    Server.AdminTablesCommon.tables @ [
        Blog.AdminGen.item
        Blog.AdminGen.itemComment
        Blog.AdminGen.tag
        Blog.AdminGen.itemTag
        Blog.AdminGen.itemSnapshot
    ]
