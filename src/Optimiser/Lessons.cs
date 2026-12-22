namespace Optimiser;

// One habit coaches work on: why it matters, one rule to keep in mind during matches, a drill for free play and what to
// look for in a replay.
public record Lesson(string Id, string Title, string Skill, string Why, string Rule, string Drill, string Look)
{
    // The drill, as a step in a practice session.
    public Drill InFreePlay => new(Title, Skill, 0, Drill, "load_freeplay");
}

// What players around Diamond in 2v2 get coached on, put together on 2026-12-22 from:
// - What each rank gets wrong and should practise, by ApparentlyJack, and defence with ViolentPanda (dignitas.gg)
// - 2v2, shadowing, back post, kickoff and replay review guides (boostroom.com, gamersrdy.com, dignitas.gg)
// - "Dear Diamonds, stop hitting the ball" (r/RocketLeagueSchool)
// - 21,588 matches by rank: Smithies et al., Scientific Reports 2021 (PMC8481284). It's 1v1 only, so the words say so.
// - 242,000 League of Legends matches by place in the sitting: Sapienza et al. 2018 (PMC6030337)
public static class Lessons
{
    public static readonly Lesson[] All =
    [
        new("goalside", "Get goal side before the shot", "Defence",
            "Most saves are won before the shot, by already being between the ball and your net. In a study of 7,000 Diamond 1v1 matches, time spent goal side was one of the things that best told winners from losers, and it counted for more there than at most ranks.",
            "After every touch, I get between the ball and our net first.",
            "Hit the ball towards your own goal, race it back wide to the far post, turn to face it, and push the save out to the side.",
            "When they shot, were you between the ball and the net, or still behind the play?"),
        new("lastback", "Don't dive in as last back", "Defence",
            "Overcommitting is what coaches pull Platinum and Diamond players up on most. In 2v2 there's nobody behind you, so one missed challenge is usually a goal. Slowing them down for two seconds lets your teammate get back.",
            "If missing this means a goal, I don't go yet.",
            "Push the ball at your own net and follow it with a steady gap. Drive at it as if to challenge, pull out, and only go once it's rolled too far ahead to control.",
            "Were you last back when you went for it? What would two more seconds of waiting have done?"),
        new("read", "Read the shot from their car", "Defence",
            "You can tell where a shot is going before it's hit. If their car is under the ball, expect it high. If the ball is in front of a car on the ground, expect it low. Jumping early on a guess is how easy shots go in.",
            "Car under the ball means high. I stay down until it's hit.",
            "Roll the ball at your goal from different angles, say high or low out loud before it gets to you, and stay on the ground until you're sure.",
            "Did you jump before they hit it? What was their car telling you?"),
        new("clears", "Clear to the side, never across goal", "Defence",
            "A clear into the middle lands in front of someone facing your net. The corner, the side wall, or high and wide all buy time, even when the hit is a poor one.",
            "From our end it goes wide, every time.",
            "Roll the ball into your own corner, clear it along the side wall, then drive to the far post. Swap sides each time.",
            "Where did your last clear land, and who was facing it?"),
        new("possession", "Stop giving the ball back", "Dribbling",
            "The usual advice to Diamond players is to stop just hitting the ball. A big hit with nobody near you hands it over. A soft touch keeps it, and gives your teammate time to get into place.",
            "Nobody near me? One soft touch first.",
            "Catch every bounce with a soft first touch, keep it within two car lengths, then carry it or flick it. No big hits for the whole drill.",
            "Was anyone close enough to make you rush that touch?"),
        new("crowd", "One goes, one waits", "Recoveries",
            "When you both go for the same ball, one touch past you leaves an open net. The second player should be behind and to one side: near enough to shoot a rebound, far enough back to stop the counter.",
            "If they're going, I'm the cover.",
            "Hit the ball, turn away wide over the small pads, and come back for it from behind. Never turn back through where your teammate would be.",
            "If your teammate had lost that challenge, could you have stopped the next shot?"),
        new("chase", "Leave some for your teammate", "Recoveries",
            "You're taking most of your team's touches. It feels helpful, but your teammate stops expecting the ball, and you're often out of place when it comes back.",
            "I've just touched it, so the next one is theirs.",
            "Touch the ball once, then drive all the way round it through three small pads before you may touch it again.",
            "After your touch, did you leave, or go again from a worse spot?"),
        new("passive", "Step up sooner", "Recoveries",
            "Your teammate is taking most of your team's touches. Hanging back feels safe, but it gives the other team time, and your teammate ends up playing one against two.",
            "The moment my teammate turns away, it's my ball.",
            "Start on your far post, boost out to meet the ball before its second bounce, then get straight back.",
            "When your teammate turned away, how long was it before you got there?"),
        new("aerials", "Meet high balls in the air", "Aerials",
            "Waiting for the ball to drop hands the first touch to whoever jumps. At your rank, someone usually does. About 40 boost is enough to get up to most balls.",
            "Facing it, 40 boost, teammate behind me: I go early.",
            "Pop the ball up high and meet it before it starts to fall. Land on your wheels, facing the ball, every time.",
            "Did you wait for the bounce? Who got there first?"),
        new("popups", "Pop it up and go with it", "Pop-ups",
            "This is your own goal, and good players use it because it beats someone waiting on the ground. The first touch decides it. Too hard and the ball leaves without you.",
            "Wait for the bounce, lift it softly, match its speed.",
            "From a third of the way up the pitch, let the ball bounce once, lift it as it rises, and follow it up with short taps of boost.",
            "Was the first touch soft enough for you to catch up with it?"),
        new("shots", "Shoot sooner", "Shooting",
            "Taking more shots than the other side was among the things most linked to winning in that same 1v1 study. A plain shot on target now beats a perfect one after they're back.",
            "If I can hit the target, I hit it now.",
            "Hit the ball across the front of the goal and shoot it first time, within two seconds, from wherever it is.",
            "How many of them were in net when the chance came, and how many when you shot?"),
        new("finish", "Pick a corner before you hit it", "Shooting",
            "Aim for a part of the goal, not the goal. Look at where the defender is, and pick the side they're driving away from.",
            "I choose the corner before I get there.",
            "Say a corner out loud, then hit it. Move on only after three in a row in the corner you called.",
            "Which corner was open? Did you look?"),
        new("power", "Hit it harder", "Shooting",
            "Your shots are slower than the ones you face, so defenders get an extra moment. The power comes from hitting the middle of the ball with your nose, just after it bounces, and flipping through it.",
            "Nose through the middle, then flip.",
            "Let the ball bounce, hit it just as it comes up, flip into it, and try to put it in without a second bounce.",
            "Did you hit it with your nose, or a corner of the car?"),
        new("passing", "Look for your teammate", "Passing",
            "You set up fewer goals than the players around you. From the side of the pitch the shot is hard and the pass is easy, and one of them has to leave the net to stop it.",
            "Out wide, I look across before I shoot.",
            "Take the ball up the side wall and drop it in front of goal, slow enough that someone could hit it first time.",
            "Where was your teammate when you shot from the side?"),
        new("demos", "Take the bump that's on your way", "Recoveries",
            "At every rank above Bronze in that 1v1 study, players who gave out more demolitions than they took won more. In 2v2 it leaves them a player short for about three seconds. Don't go hunting, just use the way back.",
            "On my way back, one bump if it's in my path.",
            "Rotate back through where a defender would stand, at full speed, and still make it to your far post.",
            "On your way back, was one of them right in front of you?"),
        new("kickoffs", "Have a plan for every kickoff", "Kickoffs",
            "Whoever isn't taking the kickoff should follow it up at half distance, ready to go either way. If one goes straight in, hold back for the next two or three until it settles.",
            "Not my kickoff? I follow at half distance, ready to turn.",
            "Take the same kickoff ten times: three to push it left, three right, and four to stop it dead. Then be back on the ball within a second.",
            "Where was the second player when the kickoff was lost?"),
        new("reset", "Start again after every goal", "Kickoffs",
            "It's easy to rush the kickoff after a goal and let in another straight away. Half a minute of simple, safe play takes that away.",
            "After any goal: simple and safe for 30 seconds.",
            "Take a kickoff, then play the ball only into corners for 30 seconds while staying goal side of it.",
            "What was different about how you played the kickoff after they scored?"),
        new("pads", "Live on the small pads", "Recoveries",
            "Small pads are what Diamond players get told to practise most. Three of them on the way back are worth more than a full tank you had to leave the play for. Turning up with 40 beats not turning up.",
            "Position first, boost second. No corner boost as last back.",
            "Turn off unlimited boost in free play. Drive laps between the two goals using only small pads, touching the ball whenever it's near.",
            "How much boost did you have when they shot, and which pads did you drive past?"),
        new("recoveries", "Land ready to go", "Recoveries",
            "Slow recoveries are what hold players back just above your rank, so it pays to fix them now. Land on all four wheels, facing where the ball is going, with powerslide held as you touch down.",
            "Every jump ends on four wheels, facing the ball.",
            "Jump off at any angle, land with powerslide held, and reach the ball within two seconds of touching down.",
            "How long was it from landing to your next useful touch?"),
        new("stop", "Stop before it slides", "Car control",
            "In a study of 242,000 League of Legends matches, the chance of winning dropped by about a tenth from the first match of a sitting to the last. And what coaches say sets Champions apart from Diamonds most is being steady.",
            "Two losses in a row: ten minutes away from the screen.",
            "Before you queue, ten minutes of free play: slow, clean touches first, then full speed.",
            "In the last match, were you still making choices, or just chasing?"),
    ];

    public static Lesson Get(string? id) => All.FirstOrDefault(l => l.Id == id) ?? All.First(l => l.Id == "lastback");
}
