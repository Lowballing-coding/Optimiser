//! What the Coach needs from a replay: the goals, and how long each player spent on their own goal's side of the ball.

use boxcars::{Attribute, HeaderProp, ParserBuilder};
use serde_json::{Value, json};
use std::collections::HashMap;

#[derive(Default)]
struct Player {
    name: String,
    id: String,
    team: Option<i32>, // its team's actor
    seconds: f32,      // with the ball and their car both in play
    behind: f32,       // of those, on their own goal's side of the ball
}

pub fn summary(data: &[u8]) -> Result<Value, String> {
    let replay = ParserBuilder::new(data).must_parse_network_data().parse().map_err(|e| e.to_string())?;
    let header = |key: &str| replay.properties.iter().find(|(k, _)| k == key).map(|(_, v)| v);
    let int = |key: &str| header(key).and_then(HeaderProp::as_i32).unwrap_or(0);
    let text = |key: &str| header(key).and_then(HeaderProp::as_string).unwrap_or("");
    let goal_frames: Vec<usize> = match header("Goals") {
        Some(HeaderProp::Array(goals)) => goals
            .iter()
            .map(|g| g.iter().find(|(k, _)| k == "frame").and_then(|(_, v)| v.as_i32()).unwrap_or(0).max(0) as usize)
            .collect(),
        _ => vec![],
    };

    let (mut players, mut cars, mut teams) = (HashMap::<i32, Player>::new(), HashMap::<i32, (Option<i32>, f32)>::new(), HashMap::<i32, i32>::new());
    let mut ball: Option<(i32, f32, bool)> = None; // its actor, where it is along the pitch, and whether it's been hit
    let (mut clock, mut overtime, mut goals) = (0, false, vec![]);
    let object = |id: boxcars::ObjectId| replay.objects.get(id.0 as usize).map_or("", String::as_str);

    for (n, frame) in replay.network_frames.iter().flat_map(|f| &f.frames).enumerate() {
        for gone in &frame.deleted_actors {
            cars.remove(&gone.0);
            if ball.is_some_and(|b| b.0 == gone.0) {
                ball = None;
            }
        }
        for new in &frame.new_actors {
            let (id, name) = (new.actor_id.0, object(new.object_id));
            if name.starts_with("Archetypes.Ball.") {
                ball = Some((id, 0.0, false));
            } else if name.starts_with("Archetypes.Car.") {
                cars.insert(id, (None, f32::NAN));
            } else if let Some(team) = name.strip_prefix("Archetypes.Teams.Team") {
                teams.insert(id, team.parse().unwrap_or(-1));
            }
        }
        for update in &frame.updated_actors {
            let id = update.actor_id.0;
            match (object(update.object_id), &update.attribute) {
                ("TAGame.RBActor_TA:ReplicatedRBState", Attribute::RigidBody(body)) => {
                    if let Some(b) = ball.as_mut().filter(|b| b.0 == id) {
                        // Before a kickoff everyone is behind the ball, so that doesn't count until somebody hits it.
                        *b = (id, body.location.y, b.2 || body.location.x.abs() + body.location.y.abs() > 5.0);
                    } else if let Some(car) = cars.get_mut(&id) {
                        car.1 = body.location.y;
                    }
                }
                ("Engine.Pawn:PlayerReplicationInfo", Attribute::ActiveActor(a)) if a.active => {
                    if let Some(car) = cars.get_mut(&id) {
                        car.0 = Some(a.actor.0);
                    }
                }
                ("Engine.PlayerReplicationInfo:PlayerName", Attribute::String(name)) => players.entry(id).or_default().name = name.clone(),
                ("Engine.PlayerReplicationInfo:Team", Attribute::ActiveActor(a)) if a.active => players.entry(id).or_default().team = Some(a.actor.0),
                ("Engine.PlayerReplicationInfo:UniqueId", Attribute::UniqueId(u)) => players.entry(id).or_default().id = format!("{:?}", u.remote_id),
                ("TAGame.GameEvent_Soccar_TA:SecondsRemaining", Attribute::Int(s)) => clock = *s,
                ("TAGame.GameEvent_Soccar_TA:bOverTime", Attribute::Boolean(on)) => overtime = *on,
                _ => {}
            }
        }
        if let Some((_, at, true)) = ball {
            for (player, y) in cars.values().filter(|c| !c.1.is_nan()) {
                let Some(p) = player.and_then(|p| players.get_mut(&p)) else { continue };
                let Some(team) = p.team.and_then(|t| teams.get(&t)) else { continue };
                p.seconds += frame.delta;
                // Blue (team 0) defends the negative end.
                if (*team == 0) == (*y < at) {
                    p.behind += frame.delta;
                }
            }
        }
        if goal_frames.contains(&n) {
            goals.push((n, clock, overtime));
        }
    }

    // The header says who scored; the frames say when. One that's past the last frame has no time to jump to.
    let scored = |frame: usize, key: &str| match header("Goals") {
        Some(HeaderProp::Array(all)) => all
            .iter()
            .find(|g| g.iter().any(|(k, v)| k == "frame" && v.as_i32() == Some(frame as i32)))
            .and_then(|g| g.iter().find(|(k, _)| k == key).map(|(_, v)| v.clone())),
        _ => None,
    };
    Ok(json!({
        "Name": text("ReplayName"), "Date": text("Date"), "Size": int("TeamSize"), "Blue": int("Team0Score"), "Orange": int("Team1Score"),
        "Goals": goals.iter().map(|(n, clock, overtime)| json!({
            "Frame": n, "Clock": clock, "Overtime": overtime,
            "Team": scored(*n, "PlayerTeam").and_then(|v| v.as_i32()).unwrap_or(-1),
            "Player": scored(*n, "PlayerName").and_then(|v| v.as_string().map(str::to_owned)).unwrap_or_default(),
        })).collect::<Vec<_>>(),
        "Players": players.values().filter(|p| p.seconds > 0.0).map(|p| json!({
            "Name": p.name, "Id": p.id, "Team": p.team.and_then(|t| teams.get(&t).copied()).unwrap_or(-1), "Seconds": p.seconds, "Behind": p.behind,
        })).collect::<Vec<_>>(),
    }))
}

/// Writes the summary as JSON into `out`. Returns its length, or -1 if the file can't be read or the summary doesn't fit.
///
/// # Safety
/// `data` must hold `len` bytes and `out` must have room for `room`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn replay_summary(data: *const u8, len: usize, out: *mut u8, room: usize) -> isize {
    let (data, out) = unsafe { (std::slice::from_raw_parts(data, len), std::slice::from_raw_parts_mut(out, room)) };
    // A panic mustn't cross into C#.
    let Ok(Ok(found)) = std::panic::catch_unwind(|| summary(data)) else { return -1 };
    let text = found.to_string();
    let Some(space) = out.get_mut(..text.len()) else { return -1 };
    space.copy_from_slice(text.as_bytes());
    text.len() as isize
}
