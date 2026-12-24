"""The third company with a list of addresses, for emails and reminders. Usage: own.py <home folder>"""
import os, sys, runpy
here = os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0, here)
runpy.run_path(os.path.join(here, "third.py"), run_name="__main__")
from kit import text
text("Documents/Clients/Contacts.csv", "name,company,email,phone\nAzlan bin Omar,Perdana Holdings Berhad,azlan.omar@perdana.example,03-2222 0187\nMs Lim Hui Min,Lotus Hotel,hm.lim@lotushotel.example,04-555 0140\nEncik Faizal,Greenfield Farm,faizal@greenfield.example,06-555 0177\nMadam Goh Siew Lan,Landlord of the office,goh.sl@mail.example,012-555 0166\n")
text("Documents/HR/Addresses.txt", "Nurul Izzah: nurul@nusa.example\nRaj Kumar: raj@nusa.example\nTan Wei Ling: wl.tan@nusa.example\nHafiz Rahman: hafiz@nusa.example\nSiti Mariam: siti@nusa.example\n")
