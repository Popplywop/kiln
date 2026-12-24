# Records docs/images/demo.gif, the README's demo.
#
#   export KILN_CONNECTION="..."       # a server with AdventureWorks2022
#   mkdir -p /tmp/shop/home && cp docs/demo.sql /tmp/shop/orders.sql
#   vhs docs/demo.tape
#
# Needs VHS (https://github.com/charmbracelet/vhs) with ttyd and ffmpeg, and kiln on PATH. Kiln gets a home of
# its own, so the recording neither shows nor changes your sessions and history. VHS has no F-keys, so this uses
# the Alt and Ctrl keys that do the same.

Output docs/images/demo.gif
Set Shell "bash"
Set FontSize 15
Set Width 1240
Set Height 720
Set Padding 10
Set Framerate 20
Set TypingSpeed 70ms
Set Theme "Builtin Dark"

Hide
Type "cd /tmp/shop && clear && HOME=/tmp/shop/home kiln --no-restore"
Enter
Sleep 5s
Show
Sleep 600ms

# Autocomplete: schema, table, then a column through its alias.
Type "SELECT * FROM Prod"
Sleep 700ms
Tab
Sleep 500ms
Type "Product"
Sleep 700ms
Tab
Type " p"
Sleep 200ms
Escape
Enter
Type "WHERE p.List"
Sleep 800ms
Tab
Type " > 1000"
Sleep 300ms
Ctrl+E
Sleep 2.5s

# The debugger.
Ctrl+O
Sleep 400ms
Type "orders.sql"
Sleep 400ms
Enter
Sleep 1s
Alt+D
Sleep 1.8s
Alt+N
Sleep 700ms
Alt+N
Sleep 700ms
Alt+N
Sleep 1s
Alt+N
Sleep 1.2s
Alt+N
Sleep 900ms
Alt+N
Sleep 900ms
Alt+N
Sleep 900ms
Alt+N
Sleep 1.2s
Alt+N
Sleep 900ms
Alt+N
Sleep 2.5s
