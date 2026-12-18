using Godot;

public sealed partial class MenuSingularity : MeshInstance3D
{
	// In cube space this direction is 19.5° from +Y toward the (+X,+Y,+Z) body diagonal.
	private static readonly Vector3 SpinAxis = new Vector3(0.25f, 1f, 0.25f).Normalized();
	private Basis _restPose;
	private float _angle;

	public override void _Ready()
	{
		_restPose = Basis;
		var half = ((BoxMesh)Mesh).Size * 0.5f;
		const int samples = 12;
		var points = new Vector3[12 * samples];
		int i = 0;
		for (int a = -1; a <= 1; a += 2)
		for (int b = -1; b <= 1; b += 2)
		for (int s = 0; s < samples; s++)
		{
			float t = 2f * (s + 0.5f) / samples - 1f;
			points[i++] = half * new Vector3(t, a, b);
			points[i++] = half * new Vector3(a, t, b);
			points[i++] = half * new Vector3(a, b, t);
		}
		GetNode<CpuParticles3D>("EdgeParticles").EmissionPoints = points;
	}

	public override void _Process(double delta)
	{
		_angle = (_angle + (float)delta * (Mathf.Tau / 14f)) % Mathf.Tau;
		// Basis only: the BoxMesh origin (its center) never translates or orbits.
		Basis = _restPose * new Basis(SpinAxis, _angle);
	}
}
