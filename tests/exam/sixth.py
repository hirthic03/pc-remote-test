"""A sixth invented person, written on 25 December 2026 at 12:20 for questions that nobody has tried: a homestay by the sea, and the papers of its owner. Usage: sixth.py <home folder>"""
import os, sys, datetime
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from kit import word, pdf, text, sheet, at
D=datetime.date
sheet("Documents/Homestay/Bookings.xlsx",Bookings=[["Guest","Room","Arrives","Leaves","Persons","Price per night RM","Deposit RM","Source"],
 ["Lena Hoffmann","Coconut",D(2026,12,27),D(2027,1,2),2,180,300,"Website"],["Ahmad Fauzi","Hibiscus",D(2026,12,30),D(2027,1,1),4,240,200,"Phone"],
 ["Tom Baker","Mangrove",D(2026,12,26),D(2026,12,29),1,140,0,"Agent"],["Siew Ling","Hibiscus",D(2027,1,3),D(2027,1,7),3,240,250,"Website"],["Marco Rossi","Coconut",D(2027,1,8),D(2027,1,15),2,160,0,"Agent"]])
word("Documents/Homestay/House rules.docx","HOUSE RULES","Check-in from 3 pm, check-out until 11 am.","Breakfast from 7.30 to 10 am, RM 15 a person.","No smoking in the rooms. Pets only after asking.","The gate is locked at 11 pm. The code is given at check-in.","Free cancellation until 7 days before arrival. After that the first night has to be paid.")
word("Documents/Homestay/Agreement TravelNest.docx","AGENCY AGREEMENT","Between Rumah Ombak Homestay and TravelNest Sdn Bhd","TravelNest gets 15 percent commission on every booking through its site.","The commission is taken off before the money is paid out, on the 5th of the following month.","The agreement runs from 1 April 2026 for 24 months.","Either side may end it with three months notice.")
pdf("Documents/Homestay/Bills/Laundry December.pdf",["DOBI LAUT","Bill DL-331, 20 December 2026","Bed linen, 42 kg at RM 4.50 per kg: RM 189.00","Towels, 18 kg at RM 4.50 per kg: RM 81.00","Total: RM 270.00","Pay by 5 January 2027"])
pdf("Documents/Homestay/Bills/Boat repair.pdf",["LIMBUNGAN TOK DIN","Invoice 88/26, 11 December 2026","New propeller: RM 650.00","Work, 4 hours at RM 80.00: RM 320.00","Total: RM 970.00","Paid in cash on 12 December 2026"])
sheet("Documents/Homestay/Income 2026.xlsx",Income=[["Month","Rooms RM","Breakfast RM","Boat trips RM"],["September",5400,480,900],["October",6150,615,1150],["November",3900,330,400]])
text("Documents/Homestay/Boat trips.txt","Boat trips\nIsland tour: 9 am to 1 pm, RM 75 a person, children under 10 half price, at least 4 persons\nSunset fishing: 5 pm to 8 pm, RM 90 a person, at most 6 persons\nNo trips from 10 January to 28 February because of the monsoon\nLife jackets: 8 large, 4 small\n")
word("Documents/Homestay/Staff/Kak Ros.docx","Work agreement, Rosnah binti Mat (Kak Ros)","Cook and cleaner, 5 days a week, free on Tuesday and Wednesday","Salary: RM 1,900.00 a month from 1 June 2025","From 1 January 2027 the salary is RM 2,050.00.","14 days of leave a year, 9 taken in 2026")
pdf("Documents/Homestay/Licence.pdf",["MAJLIS DAERAH","Homestay licence no. HS-2291","Rumah Ombak, Kampung Pantai Baru","Valid from 15 February 2026 to 14 February 2027","Renewal: at least 30 days before the end, fee RM 220.00","Needed: copy of the fire certificate"])
text("Documents/Homestay/Reviews.txt","Oct 2026, Julia: Lovely place, 5 stars. The mattress in Mangrove is too soft.\nNov 2026, Hafiz: 4 stars. Breakfast was great, wifi weak in Coconut.\nNov 2026, Priyanka: 3 stars. Shower in Mangrove was cold.\nDec 2026, Wong family: 5 stars, the children loved the boat.\n")
pdf("Documents/Private/Motorbike.pdf",["Road tax and insurance, motorbike JQR 8812","Insurance until 3 March 2027","Road tax until 3 March 2027","Paid: RM 187.60"])
word("Documents/Private/Loan Dayang.docx","I, Dayang Suri, have borrowed RM 3,000.00 from Zainab Omar on 1 August 2026.","I pay back RM 250.00 on the 1st of every month, beginning on 1 September 2026.","Signed: Dayang Suri")
text("Documents/Private/Passport and visa trip Japan.txt","Trip to Japan in April 2027 with Aisyah\nPassport of Zainab: valid until 12 August 2027\nPassport of Aisyah: valid until 30 June 2029\nBudget for both: RM 9,000, flights booked for RM 3,260\nStill to do: hotel in Kyoto, rail pass\n")
text("Desktop/shopping list.txt","eggs 60\nrice 10 kg\ncooking oil 5 l\nlight bulbs 4\n")
text("Desktop/things to repair.txt","- shower in Mangrove, no hot water\n- gate motor makes noise\n- wifi repeater for Coconut\n")
text("Downloads/mail from Lena.txt","From: Lena Hoffmann\nDate: 21 December 2026\n\nDear Zainab,\nwe arrive on 27 December at about 9 pm because our flight is late. Is that possible? My husband eats no meat and no fish.\nWe would love to go on the island tour on 29 December, if there is space.\nLena\n")
word("Downloads/Surat Kelab Komputer.docx","KELAB KOMPUTER KAMPUNG PANTAI BARU","Puan Zainab dijemput memberi ceramah tentang perniagaan dalam talian.","Tarikh: Sabtu, 16 Januari 2027, jam 2.30 petang, di dewan orang ramai.","Sila maklumkan sebelum 8 Januari sama ada puan memerlukan projektor.")
now=datetime.datetime(2026,12,24,20,0).timestamp()
for i,p in enumerate(["Downloads/mail from Lena.txt","Desktop/shopping list.txt","Documents/Homestay/Bookings.xlsx","Desktop/things to repair.txt"]): os.utime(at(p),(now-i*3600,)*2)
