chat-manager-entity-me-wrap-message-possessive = [italic]{ PROPER($entity) ->
    *[false] The {$entityName}{$message}[/italic]
     [true] {$entityName}{$message}[/italic]
    }

chat-manager-entity-subtle-wrap-message-possessive = [italic][color=#d3d3ff]{ PROPER($entity) ->
    *[false] The [Name]{$entityName}[/Name]{$message}
     [true] [Name]{$entityName}[/Name]{$message}
}[/color][/italic]
