PC REMOTE

  Install          installs it, or updates it
  New code         makes a code to add your phone
  Remove phone     locks the added phone out (lost or new phone)
  Allow admin      lets your phone sign administrator commands with Face ID or fingerprint; off until you do this
  Deny admin       switches that off again
  Open door        opens the door again after you closed it from the phone
  New log          starts a new log if the old one is damaged; the old one is kept
  Check            shows whether everything is fine
  Uninstall        takes everything back

What it puts on this PC
  C:\Program Files\PcRemote       the program
  C:\ProgramData\PcRemote         your phone's record, your chats, the settings, the log,
                                  and our own copies of two AI models (about 10 GB)
  Service "PC Remote gateway"     runs under its own account with almost no rights
  Service "PC Remote AI"          runs the AI under its own account with almost no rights
  Service "PC Remote administrator"  carries out only what you signed on the phone; does nothing before "Allow admin"
  Task "PcRemote Eyes"            a helper in your own session with your normal rights: it reads the Night heartbeat
                                  and does what you ask the AI to do with your files
  The icon near the clock         click it to stop the AI on this PC at once, and to let it work again
  Tailscale                       the private network, only if it is not there yet

Nothing is reachable from the internet, and nothing here costs money.
