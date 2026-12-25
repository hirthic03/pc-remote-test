"""A fourth invented person, written on 25 December 2026 at 06:05 for questions that nobody has tried: a small bakery, and the papers of a family. Usage: fourth.py <home folder>"""
import os, sys, datetime
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from kit import word, pdf, text, sheet, at
D=datetime.date
text("Documents/Bakery/Recipes/Butter cake.txt","BUTTER CAKE (one tin, 20 cm)\nButter 250 g\nSugar 200 g\nEggs 4\nFlour 220 g\nMilk 60 ml\nBake at 170 degrees for 45 minutes.\nCost of one tin: RM 14.80, sold at RM 38.00\n")
text("Documents/Bakery/Recipes/Pandan chiffon.txt","PANDAN CHIFFON (one tin, 22 cm)\nEggs 6\nSugar 140 g\nFlour 120 g\nCoconut milk 100 ml\nPandan juice 50 ml\nBake at 160 degrees for 50 minutes. Cool it upside down.\nCost of one tin: RM 11.20, sold at RM 32.00\nContains: egg, wheat\n")
text("Documents/Bakery/Recipes/Almond cookies.txt","ALMOND COOKIES (60 pieces)\nGround almonds 200 g\nFlour 180 g\nIcing sugar 100 g\nPeanut oil 120 ml\nBake at 175 degrees for 14 minutes.\nContains: almond, peanut, wheat. No egg, no milk.\n")
sheet("Documents/Bakery/Orders December 2026.xlsx",Orders=[["Date","Customer","Item","Pieces","Price each RM","Paid"],
 [D(2026,12,3),"Farah Nadia","Butter cake",2,38,"yes"],[D(2026,12,5),"Kelvin Lau","Pandan chiffon",1,32,"yes"],[D(2026,12,12),"Surau An-Nur","Almond cookies box",10,25,"yes"],
 [D(2026,12,19),"Grace Pinto","Butter cake",3,38,"no"],[D(2026,12,22),"Kelvin Lau","Almond cookies box",4,25,"no"],[D(2026,12,24),"Farah Nadia","Pandan chiffon",2,32,"no"],[D(2026,12,31),"Hotel Seri Bayu","Butter cake",12,35,"no"]])
sheet("Documents/Bakery/Stock.xlsx",Stock=[["Item","In stock","Unit","Order when below"],["Flour",18,"kg",20],["Sugar",25,"kg",10],["Butter",6,"kg",8],["Eggs",120,"pieces",90],["Ground almonds",2,"kg",3],["Coconut milk",9,"litre",5]])
pdf("Documents/Bakery/Suppliers/Bill Tepung Jaya Dec.pdf",["TEPUNG JAYA SDN BHD","Bill TJ-20881, 2 December 2026","Flour 50 kg: RM 165.00","Sugar 25 kg: RM 78.00","Delivery: RM 15.00","Total: RM 258.00","Pay within 30 days"])
pdf("Documents/Bakery/Suppliers/Bill Tepung Jaya Nov.pdf",["TEPUNG JAYA SDN BHD","Bill TJ-20415, 4 November 2026","Flour 50 kg: RM 160.00","Sugar 25 kg: RM 78.00","Delivery: RM 15.00","Total: RM 253.00","Pay within 30 days"])
word("Documents/Bakery/Oven warranty.docx","WARRANTY","Oven: Bertoli deck oven BD-2, serial number BT20-77145","Bought from Dapur Pro on 14 July 2025","The warranty covers parts and labour for 24 months from the date of purchase.","Not covered: door glass, lamps","Service hotline: 1-800-555-019")
text("Documents/Bakery/Shifts next week.csv","day,morning,afternoon\nMonday 28 December,Liyana,Jason\nTuesday 29 December,Liyana,Mdm Rose\nWednesday 30 December,Jason,Mdm Rose\nThursday 31 December,Liyana,Jason\nFriday 1 January,closed,closed\n")
pdf("Documents/House/Home loan letter.pdf",["BANK SETIA","Home loan, house at 7 Lorong Melati 3","Loan amount: RM 320,000.00","Monthly instalment: RM 1,540.00, on the 1st of each month","Interest: 4.1 percent a year","Term: 30 years from 1 May 2021"])
pdf("Documents/House/Water bill Nov.pdf",["AIR NEGERI","Water bill, November 2026","Used: 31 cubic metres","Amount due: RM 27.40","Pay before 20 December 2026"])
pdf("Documents/House/Electricity bill Nov.pdf",["TENAGA","Electricity bill, November 2026","Used: 640 kWh","Amount due: RM 312.75","Pay before 28 December 2026"])
word("Documents/House/Roof quote Lim.docx","Quotation, Lim Roofing","Repair of the leaking roof over the kitchen: RM 2,400.00","Work takes 3 days. Can start on 11 January 2027.","Guarantee: 2 years")
word("Documents/House/Roof quote Selvam.docx","Quotation, Selvam and Sons","Repair of the kitchen roof, with new gutters: RM 2,950.00","Work takes 2 days. Can start on 4 January 2027.","Guarantee: 5 years")
word("Documents/Family/School/Letter SK Taman Melati.docx","SEKOLAH KEBANGSAAN TAMAN MELATI","Kepada ibu bapa Adam (kelas 3 Cempaka),","Sesi persekolahan baharu bermula pada 11 Januari 2027, jam 7.30 pagi.","Yuran tahunan RM 85.00 hendaklah dibayar pada hari pertama.","Sila bawa buku rekod dan dua keping gambar pasport.")
text("Documents/Family/Flight Kota Kinabalu.txt","Booking reference: Q7LMXD\nPassengers: Mei Fong, Adam, Daniel\n6 February 2027, KUL 08:15 to BKI 10:50, flight MX 2614\n10 February 2027, BKI 19:40 to KUL 22:20, flight MX 2619\nBaggage: 20 kg each\nPaid: RM 1,284.00\n")
word("Documents/Family/Hotel Kota Kinabalu.docx","Booking confirmation, Pantai Biru Hotel","Check-in 6 February 2027 after 15:00, check-out 10 February 2027 before 12:00","1 family room with breakfast, RM 290.00 a night","Free cancellation until 30 January 2027")
text("Documents/Family/Doctor Adam.txt","Adam, dentist: Dr. Shanti, Klinik Gigi Senyum, 8 January 2027, 4:30 pm\nBring: the X-ray from June\n")
text("Desktop/shopping.txt","butter 5 kg\nground almonds 2 kg\nbaking paper\nbirthday candles\n")
text("Desktop/ideas.txt","ideas for Chinese New Year\n- pineapple tarts, 24 in a box, RM 30?\n- ask Grace about gift boxes\n- close the shop from 5 to 9 February\n")
text("Downloads/message from Jason.txt","Hi Mei Fong, I cannot work on Wednesday morning, my exam is at 9. Liyana says she can take it. Jason\n")
now=datetime.datetime(2026,12,23,9,0).timestamp()
for i,p in enumerate(["Downloads/message from Jason.txt","Desktop/shopping.txt","Desktop/ideas.txt","Documents/Bakery/Orders December 2026.xlsx","Documents/Bakery/Shifts next week.csv"]): os.utime(at(p),(now-i*3600,)*2)
