#!/usr/bin/env python3
"""Builds questionnaire_en.pdf and questionnaire_fr.pdf (needs xelatex). TASKS B42.

NASA-TLX scale titles, descriptions, endpoints (Performance runs Good -> Poor) and the
12 cm / 21 tick line follow the NASA paper and pencil package v1.0 (NTRS 20000021488).
The French text is our own translation, not a validated version.
"""
import shutil
import subprocess
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent

PREAMBLE = r"""\documentclass[10pt,a4paper]{article}
\usepackage{fontspec}
\usepackage[margin=18mm,includefoot]{geometry}
\usepackage{tikz,tabularx,array,enumitem,fancyhdr,amssymb}
\setlength{\parindent}{0pt}\setlength{\parskip}{4pt}
\renewcommand{\arraystretch}{1.5}
\setlist{nosep,leftmargin=5mm}
\pagestyle{fancy}\fancyhf{}\renewcommand{\headrulewidth}{0pt}
\newcommand{\blank}[1]{\underline{\hspace{#1}}}
\newcommand{\tick}{$\square$}
\newcommand{\head}[1]{{\Large\bfseries #1}\par\vspace{1mm}\hrule\vspace{3mm}}
\newcommand{\sub}[1]{\vspace{2mm}{\large\bfseries #1}\par}
% 12 cm line, 20 equal intervals, 21 ticks
\newcommand{\tlx}[4]{\textbf{#1}\quad #2\par\vspace{1mm}
\begin{center}\begin{tikzpicture}[x=6mm,y=1mm]
\draw (0,0)--(20,0);
\foreach \i in {0,...,20} \draw (\i,0)--(\i,3);
\foreach \i in {0,2,...,20} \draw (\i,0)--(\i,4.5);
\draw[line width=0.8pt] (10,0)--(10,6);
\node[below,anchor=north] at (0,0) {\small #3};
\node[below,anchor=north] at (20,0) {\small #4};
\end{tikzpicture}\end{center}\vspace{-1mm}}
\newcommand{\sev}{1\quad 2\quad 3\quad 4\quad 5\quad 6\quad 7}
\begin{document}
"""

# (title, question before, description after, left, right)
EN = dict(
    lang="en",
    footer="FlightlyVR user study. Participant code:",
    p1="Before the task: information and consent",
    intro="You will use FlightlyVR, an application that shows a network of European airports and flight routes, "
          "and do a short task. We test the application, not you. It takes about 30 minutes per version.",
    consent=["Taking part is voluntary. You can stop at any time without giving a reason.",
             "Your answers are stored under a participant code, never under your name.",
             "The application records your actions, task times and head position in a file under the same code. It records no audio.",
             "If you use a voice command, your voice is sent to an online speech recognition service (Wit.ai, Meta).",
             "A headset can cause discomfort or nausea. Say so and we stop."],
    agree="I have read the above and agree to take part.", sign="Date and signature", sheet="This consent sheet is kept apart from your answers.",
    code="Participant code", date="Date", order="Order of versions", imm="Headset (VR)", desk="Desktop screen",
    about="Before the task: about you",
    age="Age", ages=["18--24", "25--34", "35--49", "50 or more"],
    rows=[("How often have you used a VR headset?", ["Never", "1--2 times", "Sometimes", "Often"]),
          ("How often do you play 3D video games?", ["Never", "Rarely", "Monthly", "Weekly"]),
          ("How often do you read charts or data maps?", ["Never", "Rarely", "Monthly", "Weekly"]),
          ("How well do you know European air travel?", ["Not at all", "A little", "Fairly well", "Very well"]),
          ("Do you get motion sickness (car, boat, games)?", ["Never", "Rarely", "Sometimes", "Often"])],
    p2="Before the task: what you expect",
    p2i="The experimenter has described the task. You have not used the application yet. Put an X on each line at the point that matches what you \\textbf{expect}.",
    scales=[("Mental demand", "How much mental activity (thinking, deciding, remembering, searching) do you expect to need?",
             "How much mental and perceptual activity was required (thinking, deciding, calculating, remembering, looking, searching)? Was the task easy or demanding, simple or complex?", "Low", "High"),
            ("Physical demand", "How much physical activity do you expect to need?",
             "How much physical activity was required (pushing, pulling, turning, controlling)? Was the task slow or brisk, restful or laborious?", "Low", "High"),
            ("Temporal demand", "How much time pressure do you expect to feel?",
             "How much time pressure did you feel due to the rate or pace of the task? Was the pace slow and leisurely or rapid and frantic?", "Low", "High"),
            ("Performance", "How successful do you expect to be?",
             "How successful do you think you were in accomplishing the goals of the task? How satisfied were you with your performance?", "Good", "Poor"),
            ("Effort", "How hard do you expect to have to work (mentally and physically)?",
             "How hard did you have to work (mentally and physically) to accomplish your level of performance?", "Low", "High"),
            ("Frustration", "How insecure, irritated, stressed or annoyed do you expect to feel?",
             "How insecure, discouraged, irritated, stressed and annoyed versus secure, content and relaxed did you feel during the task?", "Low", "High")],
    agreehead="Circle one number for each: 1 = strongly disagree, 7 = strongly agree.",
    expect=["Finding a given airport will be easy.", "I will understand how airports are connected.",
            "I will see how traffic changes over time.", "I will enjoy using the application.", "I will be sure of my answers."],
    after=["Finding a given airport was easy.", "I understood how airports are connected.",
           "I could see how traffic changes over time.", "I enjoyed using the application.", "I am sure of my answers."],
    comfort="How do you feel right now?", levels=["None", "Slight", "Moderate", "Severe"],
    symptoms=["Eye strain", "Headache", "Nausea", "Dizziness"],
    expectopen="What do you think this application will let you do better than a normal map or table?",
    p3="Your task: plan a trip",
    p3i="Time limit: 10 minutes. Say your answers aloud; the experimenter writes them down. You may use any control or voice command you learned in the practice. Say ``I give up'' to skip a step.",
    story="A friend lives in \\textbf{Dublin} and wants to visit \\textbf{Tromsø}, in the north of Norway.",
    steps=["Find Dublin airport and select it.",
           "With all months shown, find a way from Dublin to Tromsø with as few stops as possible. How many stops are there? At which airport or airports?",
           "Show the airports on a map of Europe. In which country is the stop?",
           "Compare Dublin airport in \\textbf{May 2020} and \\textbf{May 2023}. In which of the two months did it have more traffic? What did you look at to decide?"],
    p4="After the task: workload (NASA-TLX)", version="Version just used",
    p4i="Put an X on each line at the point that matches your experience of the task you just did. Note that \\textbf{Performance} goes from Good (left) to Poor (right).",
    p5="After the task: your opinion", compared="Compared with what you expected, the task was:",
    comp=["Much easier", "Easier", "As expected", "Harder", "Much harder"],
    opens=["What helped you most?", "What was hardest or annoying?", "What surprised you, compared with what you expected before?", "What would you change first?"],
    p6="Experimenter sheet (do not show to the participant)",
    proc=["Page 1: consent, stored apart. Pages 2 to 4 once, before the first version. Page 5 is the task card. Pages 6 and 7 after each version (print two copies).",
          "Describe the task in general terms before page 3. Do not show page 5 or the application yet.",
          "Practice 3 to 5 minutes with other airports than those of the task.",
          "Start state: start screen closed, graph view, all months, nothing selected.",
          "Start the application with \\texttt{-participant P01}. Press \\texttt{F5} when you start reading page 5 and \\texttt{F6} at the last answer or after 10 minutes.",
          "Counterbalance the order of versions across participants. For a second version, use another task of the same difficulty."],
    answers="Answers", cols=["Step", "Answer given", "Correct?", "Time"],
    score="Scoring",
    scoring="Each scale: 0 (left end) to 100 (right end) in steps of 5; a mark between two ticks takes the right one. "
            "Raw TLX = mean of the six scales (no pairwise weights). Performance already runs so that a higher value is worse. "
            "Change = after minus before. The ``before'' values are expectations, not a second NASA-TLX measurement: report them separately.",
    scols=["Scale", "Before", "After: headset", "After: desktop", "Change"], raw="Raw TLX (mean)",
    ref="NASA-TLX: Hart \\& Staveland (1988); NASA paper and pencil package v1.0. Comfort items are not the SSQ.",
)

FR = dict(
    lang="fr",
    footer="Étude utilisateur FlightlyVR. Code participant :",
    p1="Avant la tâche : information et consentement",
    intro="Vous allez utiliser FlightlyVR, une application qui montre un réseau d'aéroports européens et de liaisons aériennes, "
          "et réaliser une courte tâche. C'est l'application que nous testons, pas vous. Comptez environ 30 minutes par version.",
    consent=["La participation est volontaire. Vous pouvez arrêter à tout moment, sans vous justifier.",
             "Vos réponses sont enregistrées sous un code participant, jamais sous votre nom.",
             "L'application enregistre vos actions, les temps de la tâche et la position de la tête dans un fichier portant le même code. Elle n'enregistre pas de son.",
             "Si vous utilisez une commande vocale, votre voix est envoyée à un service de reconnaissance vocale en ligne (Wit.ai, Meta).",
             "Un casque peut provoquer une gêne ou des nausées. Dites-le et nous arrêtons."],
    agree="J'ai lu ce qui précède et j'accepte de participer.", sign="Date et signature", sheet="Cette feuille de consentement est conservée séparément de vos réponses.",
    code="Code participant", date="Date", order="Ordre des versions", imm="Casque (RV)", desk="Écran d'ordinateur",
    about="Avant la tâche : à propos de vous",
    age="Âge", ages=["18--24", "25--34", "35--49", "50 ou plus"],
    rows=[("Avez-vous déjà utilisé un casque de RV ?", ["Jamais", "1--2 fois", "Parfois", "Souvent"]),
          ("Jouez-vous à des jeux vidéo en 3D ?", ["Jamais", "Rarement", "Chaque mois", "Chaque semaine"]),
          ("Lisez-vous des graphiques ou des cartes de données ?", ["Jamais", "Rarement", "Chaque mois", "Chaque semaine"]),
          ("Connaissez-vous le transport aérien européen ?", ["Pas du tout", "Un peu", "Assez bien", "Très bien"]),
          ("Avez-vous le mal des transports (voiture, bateau, jeux) ?", ["Jamais", "Rarement", "Parfois", "Souvent"])],
    p2="Avant la tâche : vos attentes",
    p2i="La tâche vous a été décrite. Vous n'avez pas encore utilisé l'application. Placez une croix sur chaque ligne à l'endroit qui correspond à ce que vous \\textbf{attendez}.",
    scales=[("Exigence mentale", "Quelle activité mentale (réfléchir, décider, mémoriser, chercher) pensez-vous devoir fournir ?",
             "Quelle activité mentale et perceptive a été nécessaire (réfléchir, décider, calculer, mémoriser, regarder, chercher) ? La tâche était-elle facile ou exigeante, simple ou complexe ?", "Faible", "Élevée"),
            ("Exigence physique", "Quelle activité physique pensez-vous devoir fournir ?",
             "Quelle activité physique a été nécessaire (pousser, tirer, tourner, manipuler) ? La tâche était-elle lente ou rapide, reposante ou pénible ?", "Faible", "Élevée"),
            ("Exigence temporelle", "Quelle pression temporelle pensez-vous ressentir ?",
             "Quelle pression temporelle avez-vous ressentie à cause du rythme de la tâche ? Le rythme était-il lent et tranquille ou rapide et effréné ?", "Faible", "Élevée"),
            ("Performance", "Dans quelle mesure pensez-vous réussir ?",
             "Dans quelle mesure pensez-vous avoir atteint les objectifs de la tâche ? Êtes-vous satisfait(e) de votre performance ?", "Bonne", "Mauvaise"),
            ("Effort", "Quel effort (mental et physique) pensez-vous devoir fournir ?",
             "Quel effort (mental et physique) avez-vous dû fournir pour atteindre votre niveau de performance ?", "Faible", "Élevé"),
            ("Frustration", "Pensez-vous vous sentir peu sûr(e), agacé(e), stressé(e) ou contrarié(e) ?",
             "Pendant la tâche, vous êtes-vous senti(e) peu sûr(e), découragé(e), agacé(e), stressé(e) ou contrarié(e), plutôt que confiant(e), content(e) et détendu(e) ?", "Faible", "Élevée")],
    agreehead="Entourez un chiffre par ligne : 1 = pas du tout d'accord, 7 = tout à fait d'accord.",
    expect=["Trouver un aéroport donné sera facile.", "Je comprendrai comment les aéroports sont reliés.",
            "Je verrai comment le trafic évolue dans le temps.", "J'aurai du plaisir à utiliser l'application.", "Je serai sûr(e) de mes réponses."],
    after=["Trouver un aéroport donné était facile.", "J'ai compris comment les aéroports sont reliés.",
           "J'ai pu voir comment le trafic évolue dans le temps.", "J'ai eu du plaisir à utiliser l'application.", "Je suis sûr(e) de mes réponses."],
    comfort="Comment vous sentez-vous en ce moment ?", levels=["Aucune", "Légère", "Modérée", "Forte"],
    symptoms=["Fatigue des yeux", "Mal de tête", "Nausée", "Vertige"],
    expectopen="Selon vous, qu'est-ce que cette application permettra de mieux faire qu'une carte ou un tableau classique ?",
    p3="Votre tâche : préparer un voyage",
    p3i="Durée maximale : 10 minutes. Dites vos réponses à voix haute ; l'expérimentateur les note. Vous pouvez utiliser toutes les commandes (y compris vocales, en anglais) vues pendant l'entraînement. Dites « je passe » pour sauter une étape.",
    story="Un ami habite à \\textbf{Dublin} et veut visiter \\textbf{Tromsø}, dans le nord de la Norvège.",
    steps=["Trouvez l'aéroport de Dublin et sélectionnez-le.",
           "Avec tous les mois affichés (\\textit{All months}), trouvez un trajet de Dublin à Tromsø avec le moins d'escales possible. Combien y a-t-il d'escales ? Dans quel(s) aéroport(s) ?",
           "Affichez les aéroports sur une carte de l'Europe (\\textit{Map view}). Dans quel pays se trouve l'escale ?",
           "Comparez l'aéroport de Dublin en \\textbf{mai 2020} et en \\textbf{mai 2023}. Lors duquel de ces deux mois a-t-il eu le plus de trafic ? Qu'avez-vous regardé pour décider ?"],
    p4="Après la tâche : charge de travail (NASA-TLX)", version="Version utilisée",
    p4i="Placez une croix sur chaque ligne à l'endroit qui correspond à votre vécu de la tâche que vous venez de faire. Attention : \\textbf{Performance} va de Bonne (à gauche) à Mauvaise (à droite).",
    p5="Après la tâche : votre avis", compared="Par rapport à ce que vous attendiez, la tâche a été :",
    comp=["Bien plus facile", "Plus facile", "Comme prévu", "Plus difficile", "Bien plus difficile"],
    opens=["Qu'est-ce qui vous a le plus aidé ?", "Qu'est-ce qui a été le plus difficile ou gênant ?", "Qu'est-ce qui vous a surpris par rapport à vos attentes ?", "Que changeriez-vous en premier ?"],
    p6="Feuille de l'expérimentateur (ne pas montrer au participant)",
    proc=["Page 1 : consentement, conservé à part. Pages 2 à 4 une seule fois, avant la première version. La page 5 est la fiche de la tâche. Pages 6 et 7 après chaque version (imprimer deux exemplaires).",
          "Décrivez la tâche en termes généraux avant la page 3. Ne montrez pas encore la page 5 ni l'application.",
          "Entraînement de 3 à 5 minutes avec d'autres aéroports que ceux de la tâche.",
          "État de départ : écran d'accueil fermé, vue graphe, tous les mois, aucune sélection.",
          "Lancez l'application avec \\texttt{-participant P01}. Appuyez sur \\texttt{F5} au début de la lecture de la page 5 et sur \\texttt{F6} à la dernière réponse ou après 10 minutes.",
          "Contrebalancez l'ordre des versions entre participants. Pour une seconde version, utilisez une autre tâche de même difficulté."],
    answers="Réponses", cols=["Étape", "Réponse donnée", "Correct ?", "Temps"],
    score="Calcul des scores",
    scoring="Chaque échelle : de 0 (extrémité gauche) à 100 (extrémité droite) par pas de 5 ; une croix entre deux traits prend celui de droite. "
            "Raw TLX = moyenne des six échelles (sans pondération par paires). Pour la Performance, une valeur plus haute est déjà moins bonne. "
            "Écart = après moins avant. Les valeurs « avant » sont des attentes et non une seconde mesure NASA-TLX : les présenter séparément.",
    scols=["Échelle", "Avant", "Après : casque", "Après : écran", "Écart"], raw="Raw TLX (moyenne)",
    ref="NASA-TLX : Hart \\& Staveland (1988) ; dossier papier-crayon de la NASA v1.0. Traduction française faite pour cette étude, non validée. Les questions de confort ne sont pas le SSQ.",
)


def items(seq, env="itemize"):
    return "\\begin{%s}\n" % env + "".join(f"\\item {s}\n" for s in seq) + "\\end{%s}\n" % env


def boxes(options):
    return "\\quad ".join(f"\\tick~{o}" for o in options)


def likert(statements):
    rows = "".join(f"{s} & \\sev\\\\\\hline\n" for s in statements)
    return "\\begin{tabularx}{\\linewidth}{|X|c|}\\hline\n" + rows + "\\end{tabularx}\\par\\vspace{3mm}\n"


def comfort(t):
    head = " & ".join([""] + t["levels"]) + "\\\\\\hline\n"
    rows = "".join(s + " & \\tick" * 4 + "\\\\\\hline\n" for s in t["symptoms"])
    return f"\\sub{{{t['comfort']}}}\\begin{{tabularx}}{{\\linewidth}}{{|X|c|c|c|c|}}\\hline\n{head}{rows}\\end{{tabularx}}\\par\\vspace{{3mm}}\n"


def table(columns, first, spec):
    rows = "".join(f + " &" * (len(columns) - 1) + "\\\\\\hline\n" for f in first)
    return f"\\begin{{tabularx}}{{\\linewidth}}{{{spec}}}\\hline\n" + " & ".join(columns) + "\\\\\\hline\n" + rows + "\\end{tabularx}\\par\\vspace{3mm}\n"


def lines(n):
    return "\\vspace{1mm}" + "\\par\\vspace{5mm}\\hrule" * n + "\\par\\vspace{2mm}\n"


def document(t):
    s = PREAMBLE + f"\\fancyfoot[L]{{\\small {t['footer']} \\blank{{25mm}}}}\\fancyfoot[R]{{\\small \\thepage}}\n"
    # 1: consent and background
    s += f"\\thispagestyle{{empty}}\\head{{{t['p1']}}}{t['intro']}\\par {items(t['consent'])}"
    s += f"\\par\\tick~{t['agree']}\\par\\vspace{{5mm}}{t['sign']} : \\blank{{80mm}}\\par{{\\small\\itshape {t['sheet']}}}\n"
    s += f"\\newpage\\head{{{t['about']}}}{t['code']} : \\blank{{20mm}}\\quad {t['date']} : \\blank{{25mm}}\\par\n"
    s += f"{t['order']} : \\tick~{t['imm']} $\\rightarrow$ {t['desk']} \\quad \\tick~{t['desk']} $\\rightarrow$ {t['imm']}\\par\n"
    s += f"{t['age']} : {boxes(t['ages'])}\\par\n"
    for question, options in t["rows"]:
        s += f"\\vspace{{1mm}}{question}\\par\\quad {boxes(options)}\\par\n"
    # 2: expectations
    s += f"\\newpage\\head{{{t['p2']}}}{t['p2i']}\\par\n"
    for title, before, _, left, right in t["scales"]:
        s += f"\\tlx{{{title}}}{{{before}}}{{{left}}}{{{right}}}\n"
    s += f"\\newpage\\head{{{t['p2']}}}{t['agreehead']}\\par\n{likert(t['expect'])}{comfort(t)}\\sub{{{t['expectopen']}}}{lines(5)}"
    # task card
    s += f"\\newpage\\head{{{t['p3']}}}{{\\large {t['p3i']}\\par\\vspace{{6mm}}{t['story']}\\par\\vspace{{4mm}}\n"
    s += "\\begin{enumerate}[itemsep=7mm]\n" + "".join(f"\\item {x}\n" for x in t["steps"]) + "\\end{enumerate}}\n"
    # after: TLX
    s += f"\\newpage\\head{{{t['p4']}}}{t['version']} : \\tick~{t['imm']}\\quad\\tick~{t['desk']}\\par {t['p4i']}\\par\n"
    for title, _, after, left, right in t["scales"]:
        s += f"\\tlx{{{title}}}{{{after}}}{{{left}}}{{{right}}}\n"
    # after: opinion
    s += f"\\newpage\\head{{{t['p5']}}}{t['version']} : \\tick~{t['imm']}\\quad\\tick~{t['desk']}\\par {t['agreehead']}\\par\n{likert(t['after'])}"
    s += f"\\sub{{{t['compared']}}}{boxes(t['comp'])}\\par\n{comfort(t)}"
    for question in t["opens"]:
        s += f"\\sub{{{question}}}{lines(2)}"
    # experimenter
    s += f"\\newpage\\head{{{t['p6']}}}{items(t['proc'], 'enumerate')}\\sub{{{t['answers']}}}"
    s += table(t["cols"], ["1", "2", "3", "4"], "|c|X|c|c|")
    s += f"\\sub{{{t['score']}}}{t['scoring']}\\par\\vspace{{2mm}}"
    s += table(t["scols"], [x[0] for x in t["scales"]] + [t["raw"]], "|X|c|c|c|c|").replace("|X|c|c|c|c|", "|X|p{18mm}|p{28mm}|p{28mm}|p{18mm}|")
    s += f"\\vspace{{3mm}}{{\\small {t['ref']}}}\n\\end{{document}}\n"
    return s


def main():
    for t in (EN, FR):
        name = f"questionnaire_{t['lang']}"
        with tempfile.TemporaryDirectory() as build:
            tex = document(t)
            if t["lang"] == "fr":
                for mark in "?:;":
                    tex = tex.replace(f" {mark}", f"~{mark}")
            (Path(build) / f"{name}.tex").write_text(tex, encoding="utf-8")
            run = subprocess.run(["xelatex", "-interaction=nonstopmode", "-halt-on-error", f"{name}.tex"],
                                 cwd=build, capture_output=True, text=True)
            if run.returncode:
                raise SystemExit(run.stdout[-3000:])
            log = (Path(build) / f"{name}.log").read_text(errors="replace")
            overfull = [x for x in log.splitlines() if x.startswith("Overfull") or "Missing character" in x]
            shutil.copy(Path(build) / f"{name}.pdf", HERE / f"{name}.pdf")
            print(name, run.stdout.split("Output written on")[-1].split("(")[1].split(")")[0].strip(), "warnings:", overfull[:5])


if __name__ == "__main__":
    main()
