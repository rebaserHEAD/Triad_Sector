tfa-paper-ship-tax-text =
    {"[mono][head=2][color=#FFA97F]TRIAD FRONTIER ASSOCIATION[/color]"}
    {"[italic]SHIP TAX REPORT[/italic][/head]"}
    {"[bold]Sent to:[/bold]"} {$name}
    {"[bold]Ship name:[/bold]"} {$ship}
    {"[bold]Sent at:[/bold]"} {$time}
    {"[color=#FFA97F]▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬[/color]"}

    {"[head=3]Tax expenses:[/head]"}
    {"[color=#383838]▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬[/color]"}
    {$list}
    {"[color=#383838]▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬[/color]"}

    {$subtext}
    {"              "}
    {"              "}
    {"              "}
    {"              "}
    {"              "}
    {"              "}
    {"              "}

tfa-paper-ship-tax-type-Default = Default
tfa-paper-ship-tax-type-Hazard = Hazards
tfa-paper-ship-tax-type-HazardousMaterial = Hazardous Materials
tfa-paper-ship-tax-type-DangerousPowerSource = Dangerous Power Sources
tfa-paper-ship-tax-type-ArmorDensity = Armor Density
tfa-paper-ship-tax-type-Explosive = Explosives
tfa-paper-ship-tax-type-UnsafeChemStorage = Unsafe Chemical Storage
tfa-paper-ship-tax-type-SlippingHazard = Slipping Hazard

tfa-paper-ship-tax-next-retrieve = [color=darkred]You owe {$total} credits in taxes on the next retrieval of {$ship}.[/color]
tfa-paper-ship-tax-next-cycle = [color=#997116]You owe {$total} credits in taxes on the next retrieval of {$ship} after {$date}.[/color]

tfa-paper-ship-clean-text =
    {"[mono][head=2][color=#FFA97F]TRIAD FRONTIER ASSOCIATION[/color]"}
    {"[italic]SHIP CLEANING REPORT[/italic][/head]"}
    {"[bold]Sent to:[/bold]"} {$name}
    {"[bold]Ship name:[/bold]"} {$ship}
    {"[bold]Sent at:[/bold]"} {$time}
    {"[color=#FFA97F]▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬[/color]"}

    {"[head=3]Items removed:[/head]"}
    {"[color=#383838]▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬[/color]"}
    {$list}
    {"[color=#383838]▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬▬[/color]"}

    {"[bold]Total entities:[/bold]"} {$count}
    {"[bold]Sale value:[/bold]"} ${$gross}
    {"[bold]Tax:[/bold]"} ${$tax}
    {"[bold]Paid out:[/bold]"} ${$net}
    {"              "}
    {"              "}
    {"              "}
    {"              "}

tfa-paper-ship-clean-line = {$item} : {$quantity}x
tfa-paper-ship-clean-line-stacked = {$item} : {$quantity}x ({$entities} stacks)
tfa-paper-ship-clean-blank = Blank entity (no prototype)

tfa-paper-deposit-box-notice-artifact-blacklist =
    {"Due to a number of incidents at the safety deposit box storage facilities, we will no longer be accepting artifacts for storage. We thank you for understanding."}
    {"              "}
    {"              "}
    {"              "}
    {"[bold]- TFA Vault Management[/bold]"}
