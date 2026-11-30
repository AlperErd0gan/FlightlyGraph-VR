#!/usr/bin/env python3
"""Builds questionnaire_en.pdf and questionnaire_fr.pdf (needs xelatex). TASKS B42.

Short version: two pages to fill in (before, after), a task card and an experimenter sheet.
NASA-TLX scale titles, endpoints (Performance runs Good -> Poor) and the 12 cm / 21 tick
line follow the NASA paper and pencil package v1.0 (NTRS 20000021488); the questions under
them are shortened, so report it as adapted. The French text is our own, not validated.
"""
import shutil
import subprocess
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent

PREAMBLE = r"""\documentclass[10pt,a4paper]{article}
\usepackage{fontspec}
\usepackage[margin=14mm,includefoot,footskip=8mm]{geometry}
\usepackage{tikz,tabularx,array,enumitem,fancyhdr,amssymb}
\setlength{\parindent}{0pt}\setlength{\parskip}{3pt}
\renewcommand{\arraystretch}{1.35}
\setlist{nosep,leftmargin=5mm}
\pagestyle{fancy}\fancyhf{}\renewcommand{\headrulewidth}{0pt}
\newcommand{\blank}[1]{\underline{\hspace{#1}}}
\newcommand{\tick}{$\square$}
\newcommand{\head}[1]{{\Large\bfseries #1}\par\vspace{1mm}\hrule\vspace{2mm}}
\newcommand{\sub}[1]{\vspace{2mm}{\bfseries #1}\par}
% title and question on the left; 12 cm line, 20 equal intervals, 21 ticks on the right
\newcommand{\tlx}[4]{\noindent\begin{minipage}[c]{46mm}\raggedright\textbf{#1}\par{\footnotesize #2}\end{minipage}\hfill
\begin{minipage}[c]{135mm}\centering\begin{tikzpicture}[x=6mm,y=1mm]
\draw (0,0)--(20,0);
\foreach \i in {0,...,20} \draw (\i,0)--(\i,2.5);
\foreach \i in {0,2,...,20} \draw (\i,0)--(\i,4);
\draw[line width=0.8pt] (10,0)--(10,5.5);
\node[below,anchor=north] at (0,0) {\footnotesize #3};
\node[below,anchor=north] at (20,0) {\footnotesize #4};
\end{tikzpicture}\end{minipage}\par\vspace{2.5mm}}
\newcommand{\sev}{1\quad 2\quad 3\quad 4\quad 5\quad 6\quad 7}
\begin{document}
"""

# (title, question before, description after, left, right)
EN = dict(
    lang="en",
    footer="FlightlyVR user study. Participant code:",
    p1="Before you start",
    consent="You will do a short task with FlightlyVR, an app showing European airports and flight routes. We test the app, not you. "
            "Taking part is voluntary and you can stop at any time. No name is collected, only a code. The app logs your actions, times "
            "and head position, not audio; a voice command is sent to an online speech service (Wit.ai, Meta). A headset can cause nausea: say so and we stop.",
    agree="I agree to take part.",
    code="Code", date="Date", order="First version", imm="Headset (VR)", desk="Desktop screen",
    rows=[("VR headset used before?", ["Never", "1--2 times", "Often"]),
          ("3D video games?", ["Never", "Sometimes", "Often"]),
          ("Motion sickness?", ["Never", "Sometimes", "Often"])],
    expecthead="What do you \\textbf{expect} from the task? Put an X on each line.",
    scales=[("Mental demand", "How much thinking and searching?", "Low", "High"),
            ("Physical demand", "How much physical activity?", "Low", "High"),
            ("Temporal demand", "How much time pressure?", "Low", "High"),
            ("Performance", "How successful?", "Good", "Poor"),
            ("Effort", "How hard must you work?", "Low", "High"),
            ("Frustration", "How stressed or annoyed?", "Low", "High")],
    done=["How much thinking and searching was needed?", "How much physical activity was needed?", "How much time pressure did you feel?",
          "How successful were you?", "How hard did you have to work?", "How stressed or annoyed did you feel?"],
    agreehead="Circle: 1 = strongly disagree, 7 = strongly agree.",
    expect=["Finding an airport will be easy.", "I will understand how airports are connected.", "I will enjoy using the app."],
    after=["Finding an airport was easy.", "I understood how airports are connected.", "I enjoyed using the app."],
    p2="After the task", version="Version just used",
    p2i="Rate the task you \\textbf{just did}. Note: Performance goes from Good (left) to Poor (right).",
    comfort="Any discomfort now (eyes, head, nausea)?", levels=["None", "Slight", "Moderate", "Severe"],
    compared="Compared with what you expected:", comp=["Easier", "As expected", "Harder"],
    opens=["What helped you most?", "What was hardest, or what would you change?"],
    p3="Your task: plan a trip",
    p3i="Time limit: 10 minutes. Say your answers aloud. You may use any control or voice command you practised. Say ``I give up'' to skip a step.",
    story="A friend lives in \\textbf{Dublin} and wants to visit \\textbf{Tromsø}, in the north of Norway.",
    steps=["Find Dublin airport and select it.",
           "With all months shown, find a way from Dublin to Tromsø with as few stops as possible. How many stops? At which airport?",
           "Show the airports on a map of Europe. In which country is the stop?",
           "Compare Dublin airport in \\textbf{May 2020} and \\textbf{May 2023}. In which month did it have more traffic?"],
    ctrlhead="Helpful controls",
    ctrlcols=["To do this", "Headset (controllers)", "Desktop (mouse, keyboard)"],
    ctrls=[("Look around", "turn your head", "hold right mouse button and drag"),
           ("Move", "hold trigger on the floor, release", "W A S D, scroll wheel"),
           ("See an airport's name", "point at it", "hover the mouse on it"),
           ("Select an airport", "point at it, trigger", "click it"),
           ("Route to a second airport", "hold trigger on it (or press A / X)", "Shift + click it"),
           ("Clear the selection", "trigger on empty space", "Esc"),
           ("\\textbf{Menu} (dashboard)", "\\textbf{Menu} on the left wrist, or left menu button", "\\textbf{Menu} button (lower left), or F1"),
           ("Map of Europe / 3D", "B", "M"),
           ("Timeline (months)", "Menu, then \\textbf{Timeline}", "T"),
           ("Pick a month / all of them", "drag the slider; \\textbf{All months}", "drag the slider; \\textbf{All months}"),
           ("Back to the graph centre", "press the right stick", "H"),
           ("Voice command", "hold Y, speak, release", "hold N, speak, release")],
    voice="Voice examples (replace the city): ``show Lisbon'', ``route from Lisbon to Oslo'', ``map view'', ``3D view''. ``help'' lists more.",
    p4="Experimenter sheet (do not show)",
    proc=["Per participant: page 1 once, page 2 after each version. Page 3 has the task and the controls: during practice, fold or cover the task half; leave the sheet with them during the task.",
          "Describe the task in general terms before page 1. Practice 3 to 5 minutes with other airports.",
          "Start state: start screen closed, graph view, all months, nothing selected.",
          "Start with \\texttt{-participant P01}. \\texttt{F5} when the task starts, \\texttt{F6} at the last answer or after 10 minutes.",
          "Change the version order between participants. A second version needs another task of the same difficulty."],
    answers="Answers", cols=["Step", "Answer given", "Correct?", "Time"],
    score="Scoring",
    scoring="Each line: 0 (left) to 100 (right) in steps of 5; a mark between two ticks takes the right one. Workload = mean of the six lines "
            "(Raw TLX). The ``before'' values are expectations: report them separately from the after values.",
    ref="Adapted from NASA-TLX (Hart \\& Staveland, 1988) with shortened questions.",
)

FR = dict(
    lang="fr",
    footer="Étude utilisateur FlightlyVR. Code participant :",
    p1="Avant de commencer",
    consent="Vous allez faire une courte tâche avec FlightlyVR, une application montrant des aéroports européens et des liaisons aériennes. "
            "Nous testons l'application, pas vous. La participation est volontaire et vous pouvez arrêter à tout moment. Aucun nom n'est recueilli, "
            "seulement un code. L'application enregistre vos actions, les temps et la position de la tête, pas le son ; une commande vocale est "
            "envoyée à un service en ligne (Wit.ai, Meta). Un casque peut donner la nausée : dites-le et nous arrêtons.",
    agree="J'accepte de participer.",
    code="Code", date="Date", order="Première version", imm="Casque (RV)", desk="Écran d'ordinateur",
    rows=[("Casque de RV déjà utilisé ?", ["Jamais", "1--2 fois", "Souvent"]),
          ("Jeux vidéo en 3D ?", ["Jamais", "Parfois", "Souvent"]),
          ("Mal des transports ?", ["Jamais", "Parfois", "Souvent"])],
    expecthead="Qu'\\textbf{attendez}-vous de la tâche ? Placez une croix sur chaque ligne.",
    scales=[("Exigence mentale", "Combien de réflexion et de recherche ?", "Faible", "Élevée"),
            ("Exigence physique", "Combien d'activité physique ?", "Faible", "Élevée"),
            ("Exigence temporelle", "Quelle pression temporelle ?", "Faible", "Élevée"),
            ("Performance", "Quelle réussite ?", "Bonne", "Mauvaise"),
            ("Effort", "Quel effort à fournir ?", "Faible", "Élevé"),
            ("Frustration", "Quel stress ou agacement ?", "Faible", "Élevée")],
    done=["Combien de réflexion et de recherche a-t-il fallu ?", "Combien d'activité physique a-t-il fallu ?",
          "Quelle pression temporelle avez-vous ressentie ?", "Avez-vous réussi ?", "Quel effort avez-vous dû fournir ?",
          "Vous êtes-vous senti(e) stressé(e) ou agacé(e) ?"],
    agreehead="Entourez : 1 = pas du tout d'accord, 7 = tout à fait d'accord.",
    expect=["Trouver un aéroport sera facile.", "Je comprendrai comment les aéroports sont reliés.", "J'aurai du plaisir à utiliser l'application."],
    after=["Trouver un aéroport était facile.", "J'ai compris comment les aéroports sont reliés.", "J'ai eu du plaisir à utiliser l'application."],
    p2="Après la tâche", version="Version utilisée",
    p2i="Évaluez la tâche que vous \\textbf{venez de faire}. Attention : Performance va de Bonne (à gauche) à Mauvaise (à droite).",
    comfort="Une gêne maintenant (yeux, tête, nausée) ?", levels=["Aucune", "Légère", "Modérée", "Forte"],
    compared="Par rapport à vos attentes :", comp=["Plus facile", "Comme prévu", "Plus difficile"],
    opens=["Qu'est-ce qui vous a le plus aidé ?", "Qu'est-ce qui a été le plus difficile, ou que changeriez-vous ?"],
    p3="Votre tâche : préparer un voyage",
    p3i="Durée maximale : 10 minutes. Dites vos réponses à voix haute. Vous pouvez utiliser toutes les commandes (voix en anglais) vues à l'entraînement. Dites « je passe » pour sauter une étape.",
    story="Un ami habite à \\textbf{Dublin} et veut visiter \\textbf{Tromsø}, dans le nord de la Norvège.",
    steps=["Trouvez l'aéroport de Dublin et sélectionnez-le.",
           "Avec tous les mois affichés (\\textit{All months}), trouvez un trajet de Dublin à Tromsø avec le moins d'escales possible. Combien d'escales ? Dans quel aéroport ?",
           "Affichez les aéroports sur une carte de l'Europe (\\textit{Map view}). Dans quel pays se trouve l'escale ?",
           "Comparez l'aéroport de Dublin en \\textbf{mai 2020} et en \\textbf{mai 2023}. Lors duquel de ces mois a-t-il eu le plus de trafic ?"],
    ctrlhead="Commandes utiles",
    ctrlcols=["Pour faire ceci", "Casque (manettes)", "Ordinateur (souris, clavier)"],
    ctrls=[("Regarder autour", "tourner la tête", "bouton droit maintenu et glisser"),
           ("Se déplacer", "maintenir la gâchette vers le sol, relâcher", "W A S D, molette"),
           ("Voir le nom d'un aéroport", "le viser", "passer la souris dessus"),
           ("Sélectionner un aéroport", "le viser, gâchette", "cliquer dessus"),
           ("Trajet vers un 2e aéroport", "maintenir la gâchette dessus (ou A / X)", "Maj + clic dessus"),
           ("Effacer la sélection", "gâchette dans le vide", "Échap"),
           ("\\textbf{Menu} (tableau de bord)", "\\textbf{Menu} au poignet gauche, ou bouton menu gauche", "bouton \\textbf{Menu} (en bas à gauche), ou F1"),
           ("Carte d'Europe / 3D", "B", "M"),
           ("Chronologie (mois)", "Menu, puis \\textbf{Timeline}", "T"),
           ("Choisir un mois / tous", "faire glisser le curseur ; \\textbf{All months}", "faire glisser le curseur ; \\textbf{All months}"),
           ("Revenir au centre du graphe", "appuyer sur le stick droit", "H"),
           ("Commande vocale", "maintenir Y, parler, relâcher", "maintenir N, parler, relâcher")],
    voice="Exemples vocaux, en anglais (changez la ville) : « show Lisbon », « route from Lisbon to Oslo », « map view », « 3D view ». « help » en liste d'autres.",
    p4="Feuille de l'expérimentateur (ne pas montrer)",
    proc=["Par participant : page 1 une fois, page 2 après chaque version. La page 3 contient la tâche et les commandes : pendant l'entraînement, cachez la partie tâche ; laissez la feuille pendant la tâche.",
          "Décrivez la tâche en termes généraux avant la page 1. Entraînement de 3 à 5 minutes avec d'autres aéroports.",
          "État de départ : écran d'accueil fermé, vue graphe, tous les mois, aucune sélection.",
          "Lancez avec \\texttt{-participant P01}. \\texttt{F5} au début de la tâche, \\texttt{F6} à la dernière réponse ou après 10 minutes.",
          "Changez l'ordre des versions entre participants. Une seconde version demande une autre tâche de même difficulté."],
    answers="Réponses", cols=["Étape", "Réponse donnée", "Correct ?", "Temps"],
    score="Calcul des scores",
    scoring="Chaque ligne : de 0 (gauche) à 100 (droite) par pas de 5 ; une croix entre deux traits prend celui de droite. Charge = moyenne des six "
            "lignes (Raw TLX). Les valeurs « avant » sont des attentes : les présenter séparément des valeurs après.",
    ref="Adapté du NASA-TLX (Hart \\& Staveland, 1988), questions raccourcies ; traduction faite pour cette étude, non validée.",
)


def items(seq, env="itemize"):
    return "\\begin{%s}\n" % env + "".join(f"\\item {s}\n" for s in seq) + "\\end{%s}\n" % env


def boxes(options):
    return "\\quad ".join(f"\\tick~{o}" for o in options)


def likert(statements):
    rows = "".join(f"{s} & \\sev\\\\\\hline\n" for s in statements)
    return "\\begin{tabularx}{\\linewidth}{|X|c|}\\hline\n" + rows + "\\end{tabularx}\\par\\vspace{3mm}\n"


def table(columns, first, spec):
    rows = "".join(f + " &" * (len(columns) - 1) + "\\\\\\hline\n" for f in first)
    return f"\\begin{{tabularx}}{{\\linewidth}}{{{spec}}}\\hline\n" + " & ".join(columns) + "\\\\\\hline\n" + rows + "\\end{tabularx}\\par\\vspace{3mm}\n"


def lines(n):
    return "\\vspace{1mm}" + "\\par\\vspace{5.5mm}\\hrule" * n + "\\par\\vspace{1mm}\n"


def document(t):
    s = PREAMBLE + f"\\fancyfoot[L]{{\\small {t['footer']} \\blank{{25mm}}}}\\fancyfoot[R]{{\\small \\thepage}}\n"
    # 1: before
    s += f"\\head{{{t['p1']}}}{{\\small {t['consent']}}}\\par \\tick~{t['agree']}\\par\\vspace{{2mm}}"
    s += f"{t['code']} : \\blank{{20mm}}\\quad {t['date']} : \\blank{{25mm}}\\quad {t['order']} : \\tick~{t['imm']}~~\\tick~{t['desk']}\\par\\vspace{{2mm}}\n"
    s += "\\begin{tabularx}{\\linewidth}{@{}X@{}l@{}}\n" + "".join(f"{q} & {boxes(o)}\\\\\n" for q, o in t["rows"]) + "\\end{tabularx}\\par\n"
    s += f"\\sub{{{t['expecthead']}}}\\vspace{{2mm}}"
    for title, question, left, right in t["scales"]:
        s += f"\\tlx{{{title}}}{{{question}}}{{{left}}}{{{right}}}\n"
    s += f"\\sub{{{t['agreehead']}}}{likert(t['expect'])}"
    # 2: after
    s += f"\\newpage\\head{{{t['p2']}}}{t['version']} : \\tick~{t['imm']}~~\\tick~{t['desk']}\\par {t['p2i']}\\par\\vspace{{3mm}}\n"
    for (title, _, left, right), question in zip(t["scales"], t["done"]):
        s += f"\\tlx{{{title}}}{{{question}}}{{{left}}}{{{right}}}\n"
    s += f"\\sub{{{t['agreehead']}}}{likert(t['after'])}"
    s += f"\\vspace{{1mm}}\\textbf{{{t['compared']}}}\\quad {boxes(t['comp'])}\\par\\vspace{{2mm}}"
    s += f"\\textbf{{{t['comfort']}}}\\quad {boxes(t['levels'])}\\par"
    for question in t["opens"]:
        s += f"\\sub{{{question}}}{lines(2)}"
    # 3: task card
    s += f"\\newpage\\head{{{t['p3']}}}{{\\large {t['p3i']}\\par\\vspace{{6mm}}{t['story']}\\par\\vspace{{4mm}}\n"
    s += "\\begin{enumerate}[itemsep=3mm]\n" + "".join(f"\\item {x}\n" for x in t["steps"]) + "\\end{enumerate}}\n"
    s += f"\\vspace{{5mm}}\\head{{{t['ctrlhead']}}}"
    s += "\\begin{tabularx}{\\linewidth}{|p{48mm}|X|X|}\\hline\n" + " & ".join(f"\\textbf{{{c}}}" for c in t["ctrlcols"]) + "\\\\\\hline\n"
    s += "".join(" & ".join(row) + "\\\\\\hline\n" for row in t["ctrls"]) + "\\end{tabularx}\\par\\vspace{3mm}\n"
    s += t["voice"] + "\n"
    # 4: experimenter
    s += f"\\newpage\\head{{{t['p4']}}}{items(t['proc'], 'enumerate')}\\sub{{{t['answers']}}}"
    s += table(t["cols"], ["1", "2", "3", "4"], "|c|X|c|c|")
    s += f"\\sub{{{t['score']}}}{t['scoring']}\\par\\vspace{{3mm}}{{\\small {t['ref']}}}\n\\end{{document}}\n"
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
